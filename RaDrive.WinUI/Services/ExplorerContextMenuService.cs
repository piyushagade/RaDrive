using Microsoft.Win32;

namespace RaDrive.Services;

/// <summary>
/// Registers and unregisters a per-user (HKCU, zero admin elevation) File Explorer context menu
/// for RaDrive actions (Force Refresh Folder, Copy Cloud Share Link, Open RaDrive).
/// </summary>
public static class ExplorerContextMenuService
{
    private const string FileShellKey = @"Software\Classes\*\shell\RaDrive";
    private const string DirShellKey = @"Software\Classes\Directory\shell\RaDrive";
    private const string DirBgShellKey = @"Software\Classes\Directory\Background\shell\RaDrive";

    public static void SetEnabled(bool enabled)
    {
        if (!enabled)
        {
            Unregister();
            return;
        }

        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath)) return;
        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");

        RegisterRootMenu(FileShellKey, exePath, icoPath, "%1", isDirectory: false);
        RegisterRootMenu(DirShellKey, exePath, icoPath, "%1", isDirectory: true);
        RegisterRootMenu(DirBgShellKey, exePath, icoPath, "%V", isDirectory: true);
    }

    public static void Unregister()
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(FileShellKey, throwOnMissingSubKey: false); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(DirShellKey, throwOnMissingSubKey: false); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(DirBgShellKey, throwOnMissingSubKey: false); } catch { }
    }

    private static void RegisterRootMenu(string rootPath, string exePath, string icoPath, string targetArg, bool isDirectory)
    {
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(rootPath);
            if (root is null) return;
            root.SetValue("MUIVerb", "RaDrive");
            root.SetValue("SubCommands", string.Empty);
            if (File.Exists(icoPath)) root.SetValue("Icon", icoPath);

            // 1. Force Refresh Folder
            using (var refresh = root.CreateSubKey(@"shell\01_refresh"))
            {
                refresh?.SetValue("MUIVerb", "Force Refresh from Cloud");
                using var cmd = refresh?.CreateSubKey("command");
                cmd?.SetValue(string.Empty, $"\"{exePath}\" --shell-action refresh \"{targetArg}\"");
            }

            // 2. Copy Cloud Share Link
            using (var link = root.CreateSubKey(@"shell\02_sharelink"))
            {
                link?.SetValue("MUIVerb", isDirectory ? "Copy Cloud Folder Link" : "Copy Cloud Share Link");
                using var cmd = link?.CreateSubKey("command");
                cmd?.SetValue(string.Empty, $"\"{exePath}\" --shell-action link \"{targetArg}\"");
            }

            // 3. Open RaDrive
            using (var open = root.CreateSubKey(@"shell\03_open"))
            {
                open?.SetValue("MUIVerb", "Open RaDrive");
                using var cmd = open?.CreateSubKey("command");
                cmd?.SetValue(string.Empty, $"\"{exePath}\"");
            }
        }
        catch { }
    }
}
