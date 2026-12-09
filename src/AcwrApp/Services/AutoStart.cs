using System.Runtime.Versioning;
using System.Security;

namespace AcwrApp.Services;

/// <summary>
/// Starts the app (in the tray, with <c>--background</c>) when you sign in: a registry Run entry on Windows, an
/// autostart .desktop file on Linux, a LaunchAgent on macOS.
/// </summary>
public static class AutoStart
{
    public const string BackgroundArg = "--background";
    private const string Name = "AcwrApp";
    private const string MacLabel = "com.timmehtimmeh.acwrapp";

    /// <summary>The program to launch: the AppImage itself on Linux, else this executable.</summary>
    private static string? ExecutablePath =>
        Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } appImage ? appImage : Environment.ProcessPath;

    private static string LinuxFile => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x ? x
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
        "autostart", "acwrapp.desktop");

    private static string MacFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents", MacLabel + ".plist");

    public static bool IsEnabled
    {
        get
        {
            try
            {
                if (OperatingSystem.IsWindows()) return WindowsValue() != null;
                if (OperatingSystem.IsLinux()) return File.Exists(LinuxFile);
                if (OperatingSystem.IsMacOS()) return File.Exists(MacFile);
            }
            catch { /* treat as off */ }
            return false;
        }
    }

    /// <summary>Turns starting at sign-in on or off. Returns false if it couldn't be changed.</summary>
    public static bool Set(bool enabled)
    {
        try
        {
            var exe = ExecutablePath;
            if (enabled && string.IsNullOrEmpty(exe)) return false;

            if (OperatingSystem.IsWindows()) SetWindows(enabled, exe!);
            else if (OperatingSystem.IsLinux()) SetFile(LinuxFile, enabled, () =>
                "[Desktop Entry]\nType=Application\nName=Workload Ratio\n" +
                $"Exec=\"{exe}\" {BackgroundArg}\nX-GNOME-Autostart-enabled=true\nNoDisplay=false\n");
            else if (OperatingSystem.IsMacOS()) SetFile(MacFile, enabled, () =>
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
                "<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n" +
                "<plist version=\"1.0\"><dict>\n" +
                $"  <key>Label</key><string>{MacLabel}</string>\n" +
                $"  <key>ProgramArguments</key><array><string>{SecurityElement.Escape(exe)}</string><string>{BackgroundArg}</string></array>\n" +
                "  <key>RunAtLoad</key><true/>\n</dict></plist>\n");
            else return false;
            return IsEnabled == enabled;
        }
        catch
        {
            return false;
        }
    }

    private static void SetFile(string path, bool enabled, Func<string> content)
    {
        if (!enabled)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content());
    }

    [SupportedOSPlatform("windows")]
    private static object? WindowsValue()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        return key?.GetValue(Name);
    }

    [SupportedOSPlatform("windows")]
    private static void SetWindows(bool enabled, string exe)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (enabled) key.SetValue(Name, $"\"{exe}\" {BackgroundArg}");
        else key.DeleteValue(Name, throwOnMissingValue: false);
    }
}
