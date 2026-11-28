using System.IO.Pipes;
using Microsoft.UI.Xaml;
using RaDrive.Services;

namespace RaDrive;

public partial class App : Application
{
    private const string MutexName = "Local\\RaDrive_WinUI_SingleInstance_Mutex";
    private const string PipeName = "RaDrive_WinUI_Activate_Pipe";

    private Mutex? _singleInstanceMutex;
    private CancellationTokenSource? _pipeCts;

    public static SettingsService Settings { get; private set; } = null!;
    public static DriveEngineService DriveEngine { get; private set; } = null!;
    public static MainWindow? MainWin { get; private set; }

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var cmdArgs = Environment.GetCommandLineArgs();
        string? shellPayload = null;
        if (cmdArgs.Length >= 4 && string.Equals(cmdArgs[1], "--shell-action", StringComparison.OrdinalIgnoreCase))
        {
            shellPayload = $"{cmdArgs[2]}|{cmdArgs[3]}";
        }

        _singleInstanceMutex = new Mutex(true, MutexName, out var createdNew);
        if (!createdNew)
        {
            SignalExistingInstance(shellPayload);
            Exit();
            return;
        }

        Settings = new SettingsService();
        DriveEngine = new DriveEngineService(Settings);
        ExplorerContextMenuService.SetEnabled(Settings.Current.ExplorerContextMenuEnabled);

        MainWin = new MainWindow();
        ApplyAccentColor(Settings.Current.AccentColor, refreshVisualTree: false);
        ApplyTheme(Settings.Current.Theme);
        MainWin.Activate();

        StartActivationPipeServer();
    }

    public static readonly IReadOnlyList<(string Name, string Hex)> AccentPalette =
    [
        ("Neutral", "neutral"),
        ("Blue", "#0078D4"),
        ("Ember", "#E05A2B"),
        ("Indigo", "#6366F1"),
        ("Emerald", "#10893E"),
        ("Teal", "#0D9488"),
        ("Rose", "#E11D48"),
        ("Amber", "#D97706")
    ];

    public static void ApplyAccentColor(string accentKey, bool refreshVisualTree = true)
    {
        var isNeutral = string.Equals(accentKey, "neutral", StringComparison.OrdinalIgnoreCase);

        Windows.UI.Color darkFill, darkHover, darkPressed, darkFg;
        Windows.UI.Color lightFill, lightHover, lightPressed, lightFg;
        Windows.UI.Color brandBase, brandSubtle;

        if (isNeutral)
        {
            darkFill = ParseColor("#E4E4E7");
            darkHover = ParseColor("#F4F4F5");
            darkPressed = ParseColor("#D4D4D8");
            darkFg = ParseColor("#18181B");

            lightFill = ParseColor("#27272A");
            lightHover = ParseColor("#3F3F46");
            lightPressed = ParseColor("#18181B");
            lightFg = ParseColor("#FFFFFF");

            brandBase = ParseColor("#71717A");
            brandSubtle = Windows.UI.Color.FromArgb(0x22, 0x80, 0x80, 0x80);
        }
        else
        {
            var baseColor = ParseColor(accentKey);
            darkFill = baseColor;
            darkHover = AdjustBrightness(baseColor, 1.12);
            darkPressed = AdjustBrightness(baseColor, 0.86);
            darkFg = ParseColor("#FFFFFF");

            lightFill = baseColor;
            lightHover = AdjustBrightness(baseColor, 0.90);
            lightPressed = AdjustBrightness(baseColor, 0.78);
            lightFg = ParseColor("#FFFFFF");

            brandBase = baseColor;
            brandSubtle = Windows.UI.Color.FromArgb(0x24, baseColor.R, baseColor.G, baseColor.B);
        }

        var res = Application.Current.Resources;
        SetBrush(res, "BrandAccentBrush", brandBase);
        SetBrush(res, "BrandAccentSubtleBrush", brandSubtle);

        if (res.ThemeDictionaries.TryGetValue("Dark", out var darkObj) && darkObj is ResourceDictionary darkDict)
        {
            ApplyAccentToThemeDict(darkDict, darkFill, darkHover, darkPressed, darkFg);
        }

        if (res.ThemeDictionaries.TryGetValue("Light", out var lightObj) && lightObj is ResourceDictionary lightDict)
        {
            ApplyAccentToThemeDict(lightDict, lightFill, lightHover, lightPressed, lightFg);
        }

        if (refreshVisualTree && MainWin is not null)
        {
            MainWin.ApplyLiveAccentBrushes(darkFill, darkHover, darkPressed, darkFg, lightFill, lightHover, lightPressed, lightFg);
            MainWin.RefreshThemeResources(Settings.Current.Theme);
        }
    }

    private static void ApplyAccentToThemeDict(
        ResourceDictionary dict,
        Windows.UI.Color fill,
        Windows.UI.Color hover,
        Windows.UI.Color pressed,
        Windows.UI.Color fg)
    {
        dict["SystemAccentColor"] = fill;
        dict["SystemAccentColorLight1"] = hover;
        dict["SystemAccentColorLight2"] = hover;
        dict["SystemAccentColorDark1"] = pressed;
        dict["SystemAccentColorDark2"] = pressed;
        dict["TextOnAccentFillColorPrimary"] = fg;
        dict["TextOnAccentFillColorSecondary"] = fg;

        SetBrush(dict, "AccentFillColorDefaultBrush", fill);
        SetBrush(dict, "AccentFillColorSecondaryBrush", hover);
        SetBrush(dict, "AccentFillColorTertiaryBrush", pressed);
        SetBrush(dict, "AccentTextFillColorPrimaryBrush", fill);
        SetBrush(dict, "AccentTextFillColorSecondaryBrush", hover);
        SetBrush(dict, "AccentTextFillColorTertiaryBrush", pressed);

        SetBrush(dict, "TextOnAccentFillColorPrimaryBrush", fg);
        SetBrush(dict, "TextOnAccentFillColorSecondaryBrush", fg);

        SetBrush(dict, "AccentButtonBackground", fill);
        SetBrush(dict, "AccentButtonBackgroundPointerOver", hover);
        SetBrush(dict, "AccentButtonBackgroundPressed", pressed);
        SetBrush(dict, "AccentButtonForeground", fg);
        SetBrush(dict, "AccentButtonForegroundPointerOver", fg);
        SetBrush(dict, "AccentButtonForegroundPressed", fg);

        SetBrush(dict, "NavigationViewSelectionIndicatorForeground", fill);
        SetBrush(dict, "ToggleSwitchFillOn", fill);
        SetBrush(dict, "ToggleSwitchFillOnPointerOver", hover);
        SetBrush(dict, "ToggleSwitchFillOnPressed", pressed);
        SetBrush(dict, "ToggleSwitchKnobFillOn", fg);
        SetBrush(dict, "ToggleSwitchKnobFillOnPointerOver", fg);
        SetBrush(dict, "ToggleSwitchKnobFillOnPressed", fg);
        SetBrush(dict, "ProgressBarForegroundThemeBrush", fill);
    }

    private static void SetBrush(ResourceDictionary dict, string key, Windows.UI.Color color)
    {
        if (dict.TryGetValue(key, out var obj) && obj is Microsoft.UI.Xaml.Media.SolidColorBrush brush)
        {
            brush.Color = color;
        }
        else
        {
            dict[key] = new Microsoft.UI.Xaml.Media.SolidColorBrush(color);
        }
    }

    private static Windows.UI.Color ParseColor(string hex)
    {
        var clean = (hex ?? "#0078D4").TrimStart('#');
        if (clean.Length == 6 &&
            byte.TryParse(clean[..2], System.Globalization.NumberStyles.HexNumber, null, out var r) &&
            byte.TryParse(clean[2..4], System.Globalization.NumberStyles.HexNumber, null, out var g) &&
            byte.TryParse(clean[4..6], System.Globalization.NumberStyles.HexNumber, null, out var b))
        {
            return Windows.UI.Color.FromArgb(255, r, g, b);
        }
        return Windows.UI.Color.FromArgb(255, 0x00, 0x78, 0xD4);
    }

    private static Windows.UI.Color AdjustBrightness(Windows.UI.Color c, double factor)
    {
        byte Clamp(double v) => (byte)Math.Clamp((int)Math.Round(v), 0, 255);
        return Windows.UI.Color.FromArgb(c.A, Clamp(c.R * factor), Clamp(c.G * factor), Clamp(c.B * factor));
    }

    public static void ApplyTheme(string theme)
    {
        var requested = theme switch
        {
            "Dark" => ElementTheme.Dark,
            "Light" => ElementTheme.Light,
            _ => ElementTheme.Default
        };

        MainWin?.ApplyTheme(requested);
    }

    private void StartActivationPipeServer()
    {
        _pipeCts = new CancellationTokenSource();
        var token = _pipeCts.Token;

        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(token);
                    using var reader = new StreamReader(server);
                    var msg = await reader.ReadToEndAsync(token);

                    if (!string.IsNullOrWhiteSpace(msg) && msg.Contains('|'))
                    {
                        var parts = msg.Split('|', 2);
                        _ = HandleShellActionAsync(parts[0], parts[1]);
                    }
                    else
                    {
                        MainWin?.DispatcherQueue.TryEnqueue(() => MainWin.RestoreAndFocusFromTray());
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    await Task.Delay(300, token);
                }
            }
        }, token);
    }

    private static async Task HandleShellActionAsync(string action, string path)
    {
        if (string.Equals(action, "refresh", StringComparison.OrdinalIgnoreCase))
        {
            await DriveEngine.ForceRefreshMountPathAsync(path);
        }
        else if (string.Equals(action, "link", StringComparison.OrdinalIgnoreCase))
        {
            var (ok, url, _) = await DriveEngine.GetShareLinkForPathAsync(path);
            if (ok && !string.IsNullOrWhiteSpace(url))
            {
                MainWin?.DispatcherQueue.TryEnqueue(() =>
                {
                    var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
                    dp.SetText(url);
                    Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
                });
            }
        }
    }

    private static void SignalExistingInstance(string? payload = null)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(1200);
            using var writer = new StreamWriter(client) { AutoFlush = true };
            writer.Write(payload ?? "ACTIVATE");
        }
        catch { }
    }

    public void ShutdownCleanly()
    {
        try
        {
            _pipeCts?.Cancel();
            _pipeCts?.Dispose();
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
        }
        catch { }
    }
}
