using System.Text.Json;
using Microsoft.Win32;
using RaDrive.Models;

namespace RaDrive.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppRunValueName = "RaDrive";

    public string AppDataDirectory { get; }
    public string SettingsPath { get; }

    public AppSettings Current { get; private set; }

    public event EventHandler<AppSettings>? SettingsChanged;

    public SettingsService()
    {
        AppDataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RaDrive");
        Directory.CreateDirectory(AppDataDirectory);
        SettingsPath = Path.Combine(AppDataDirectory, "settings.json");
        Current = Load();
    }

    private AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var parsed = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (parsed is not null)
                {
                    if (string.IsNullOrWhiteSpace(parsed.CacheDirectory))
                    {
                        parsed.CacheDirectory = Path.Combine(AppDataDirectory, "Cache");
                    }
                    if (parsed.WindowWidth < 680) parsed.WindowWidth = 1120;
                    if (parsed.WindowHeight < 500) parsed.WindowHeight = 740;
                    return parsed;
                }
            }
        }
        catch
        {
            // Fall back to defaults on corrupted file
        }

        return new AppSettings
        {
            CacheDirectory = Path.Combine(AppDataDirectory, "Cache")
        };
    }

    public void Save(AppSettings? updated = null, bool notify = true)
    {
        if (updated is not null)
        {
            Current = updated;
        }

        try
        {
            Directory.CreateDirectory(AppDataDirectory);
            var json = JsonSerializer.Serialize(Current, JsonOptions);
            File.WriteAllText(SettingsPath, json);
            ApplyAutoStart(Current.AutoStartOnBoot);
        }
        catch
        {
            // Ignore write errors on shutdown race
        }

        if (notify)
        {
            SettingsChanged?.Invoke(this, Current);
        }
    }

    private static void ApplyAutoStart(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null) return;

            if (enabled)
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath))
                {
                    key.SetValue(AppRunValueName, $"\"{exePath}\"");
                }
            }
            else
            {
                key.DeleteValue(AppRunValueName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // Ignore registry permission issues
        }
    }
}
