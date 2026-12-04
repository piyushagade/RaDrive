using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using RaDrive.Models;

namespace RaDrive.Services;

public sealed class NetworkHintResult
{
    public string? HintMessage { get; init; }
    public bool IsTailscale { get; init; }
    public bool TailscaleConnected { get; init; }
    public bool TailscaleInstalled { get; init; }
}

public static class NetworkDiagnosticsService
{
    /// <summary>
    /// Fast pre-flight check (&lt;50ms) before spawning rclone: fails immediately if the target is a Tailscale
    /// address and the local Tailscale adapter is disconnected.
    /// </summary>
    public static string? CheckPreFlightBlocker(DriveConfig config)
    {
        var host = ExtractHost(config);
        if (string.IsNullOrWhiteSpace(host)) return null;

        var hostLower = host.ToLowerInvariant();
        var isTsHost = hostLower.EndsWith(".ts.net", StringComparison.Ordinal);

        if (!isTsHost)
        {
            if (IPAddress.TryParse(host, out var parsedIp))
            {
                isTsHost = IsTailscaleCgnatIp(parsedIp);
            }
            else
            {
                try
                {
                    var addrs = Dns.GetHostAddresses(host);
                    isTsHost = addrs.Any(IsTailscaleCgnatIp);
                }
                catch { }
            }
        }

        if (isTsHost && !IsTailscaleConnected())
        {
            return "Tailscale is disconnected — connect to your tailnet and retry.";
        }

        return null;
    }

    public static NetworkHintResult AnalyzeConnectionFailure(DriveConfig config, string errorMessage)
    {
        // Don't append VPN hints for clear authentication errors
        var errLower = (errorMessage ?? string.Empty).ToLowerInvariant();
        if (errLower.Contains("authentication failed") || errLower.Contains("invalid username") ||
            errLower.Contains("permission denied") || errLower.Contains("oauth session expired"))
        {
            return new NetworkHintResult();
        }

        var host = ExtractHost(config);
        if (string.IsNullOrWhiteSpace(host))
        {
            return new NetworkHintResult();
        }

        var hostLower = host.ToLowerInvariant();
        IPAddress? ip = null;
        if (!IPAddress.TryParse(host, out ip))
        {
            // Try fast DNS resolution only if not already a host-not-found error
            if (!errLower.Contains("host not found") && !errLower.Contains("could not resolve"))
            {
                try
                {
                    var addrs = Dns.GetHostAddresses(host);
                    ip = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                }
                catch { }
            }
        }

        var tsInstalled = FindTailscaleGuiPath() is not null || FindTailscaleCliPath() is not null;
        var tsConnected = IsTailscaleConnected();

        // 1. Tailscale detection (100.64.0.0/10 CGNAT range or *.ts.net MagicDNS)
        if (hostLower.EndsWith(".ts.net", StringComparison.Ordinal) || (ip is not null && IsTailscaleCgnatIp(ip)))
        {
            var hint = !tsConnected
                ? "Tailscale is disconnected — connect to your tailnet and retry."
                : "Tailscale node unreachable — check that the remote device is online in your tailnet.";

            return new NetworkHintResult
            {
                HintMessage = hint,
                IsTailscale = true,
                TailscaleConnected = tsConnected,
                TailscaleInstalled = tsInstalled
            };
        }

        // 2. Private LAN / VPN detection (RFC 1918 IPs or local/internal domains)
        var isPrivateIp = ip is not null && IsPrivateRfc1918Ip(ip);
        var isLocalDomain = hostLower.EndsWith(".local", StringComparison.Ordinal)
                         || hostLower.EndsWith(".lan", StringComparison.Ordinal)
                         || hostLower.EndsWith(".home", StringComparison.Ordinal)
                         || hostLower.EndsWith(".home.arpa", StringComparison.Ordinal)
                         || hostLower.EndsWith(".internal", StringComparison.Ordinal)
                         || hostLower.EndsWith(".localdomain", StringComparison.Ordinal);

        if (isPrivateIp || isLocalDomain)
        {
            var vpnHint = tsInstalled && !tsConnected
                ? "Private network unreachable — connect to your LAN, Tailscale tailnet, or VPN and retry."
                : "Private network unreachable — check that you're on your LAN or VPN (Tailscale / WireGuard / ZeroTier).";

            return new NetworkHintResult
            {
                HintMessage = vpnHint,
                IsTailscale = tsInstalled && !tsConnected,
                TailscaleConnected = tsConnected,
                TailscaleInstalled = tsInstalled
            };
        }

        return new NetworkHintResult();
    }

    public static string AppendHintIfRelevant(DriveConfig config, string errorMessage)
    {
        var analysis = AnalyzeConnectionFailure(config, errorMessage);
        if (string.IsNullOrWhiteSpace(analysis.HintMessage))
            return errorMessage;

        // Replace verbose timeout/unreachable text with the concise, actionable one-liner
        return analysis.HintMessage;
    }

    public static bool IsTailscaleConnected()
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                var name = (nic.Name + " " + nic.Description).ToLowerInvariant();
                if (!name.Contains("tailscale")) continue;

                var props = nic.GetIPProperties();
                if (props.UnicastAddresses.Any(u =>
                    u.Address.AddressFamily == AddressFamily.InterNetwork &&
                    IsTailscaleCgnatIp(u.Address)))
                {
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    public static bool IsTailscaleInstalled() =>
        FindTailscaleGuiPath() is not null || FindTailscaleCliPath() is not null;

    public static bool LaunchTailscale()
    {
        var gui = FindTailscaleGuiPath();
        if (gui is not null)
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = gui, UseShellExecute = true });
                return true;
            }
            catch { }
        }

        var cli = FindTailscaleCliPath();
        if (cli is not null)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = cli,
                    Arguments = "up",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                return true;
            }
            catch { }
        }

        return false;
    }

    private static string? FindTailscaleGuiPath()
    {
        string[] candidates =
        [
            @"C:\Program Files\Tailscale\tailscale-ipn.exe",
            @"C:\Program Files (x86)\Tailscale\tailscale-ipn.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tailscale", "tailscale-ipn.exe")
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string? FindTailscaleCliPath()
    {
        string[] candidates =
        [
            @"C:\Program Files\Tailscale\tailscale.exe",
            @"C:\Program Files (x86)\Tailscale\tailscale.exe"
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string? ExtractHost(DriveConfig config)
    {
        if (!string.IsNullOrWhiteSpace(config.Server))
        {
            var raw = config.Server.Trim();
            if (raw.Contains("://") && Uri.TryCreate(raw, UriKind.Absolute, out var u))
                return u.Host;
            var slash = raw.IndexOf('/');
            if (slash >= 0) raw = raw[..slash];
            var colon = raw.LastIndexOf(':');
            if (colon > 0 && !raw.Contains(']')) raw = raw[..colon];
            return raw;
        }

        if (!string.IsNullOrWhiteSpace(config.Endpoint))
        {
            var ep = config.Endpoint.Trim();
            if (!ep.Contains("://")) ep = "https://" + ep;
            if (Uri.TryCreate(ep, UriKind.Absolute, out var uri))
                return uri.Host;
        }

        return null;
    }

    // Tailscale CGNAT IPv4 range: 100.64.0.0/10 (100.64.0.0 - 100.127.255.255)
    private static bool IsTailscaleCgnatIp(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        return b[0] == 100 && b[1] >= 64 && b[1] <= 127;
    }

    // RFC 1918 Private IPv4 ranges: 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16
    private static bool IsPrivateRfc1918Ip(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        return b[0] == 10
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            || (b[0] == 192 && b[1] == 168);
    }
}
