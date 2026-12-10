using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AcwrApp.Services;

/// <summary>
/// Registers .acwrbackup files with the system, for the current user only (no admin rights): their own icon,
/// double-click to restore, and on Windows a thumbnail handler that draws the number of rides on each file's icon.
/// Done at every start of an installed copy (it's quick and keeps paths right after updates or moving the AppImage),
/// and undone when the app is uninstalled. A copy you build or unzip yourself isn't installed: Settings → Your data
/// has a button to set the file type up for it (after which it, too, keeps it up to date at every start).
/// </summary>
public static partial class FileAssociation
{
    public const string Extension = ".acwrbackup";
    private const string ProgId = "AcwrApp.Backup";
    private const string MimeType = "application/x-acwr-backup";
    private const string Description = "Workload Ratio backup";

    /// <summary>The Windows thumbnail handler (AcwrThumbnails.dll, next to the app). Must match ThumbnailProvider.ClassId.</summary>
    private const string ThumbnailClsid = "{8E3B6E0E-4C1A-4B5B-9E7A-3C2F1D6A9B41}";
    private const string IThumbnailProviderKey = "{e357fccd-a995-4576-b01f-234630154e96}";

    private static string? Executable =>
        Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } appImage ? appImage : Environment.ProcessPath;

    private static string AppFile(string name) => Path.Combine(AppContext.BaseDirectory, name);

    /// <summary>
    /// How to start this copy, without the file argument: the app itself, or when it was started as
    /// "dotnet AcwrApp.dll" (a build you run yourself), dotnet with the app's DLL.
    /// </summary>
    private static string? StartCommand
    {
        get
        {
            if (Executable is not { } exe) return null;
            return Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
                ? $"\"{exe}\" \"{AppFile("AcwrApp.dll")}\""
                : $"\"{exe}\"";
        }
    }

    /// <summary>Whether this system can have the file type set up (Windows and Linux).</summary>
    public static bool Supported => OperatingSystem.IsWindows() || OperatingSystem.IsLinux();

    /// <summary>Whether the ride-count thumbnail handler (AcwrThumbnails.dll) came with this copy (Windows).</summary>
    public static bool HasThumbnailHandler => OperatingSystem.IsWindows() && File.Exists(AppFile("AcwrThumbnails.dll"));

    /// <summary>Who .acwrbackup files belong to: no one, this copy of the app, or another copy.</summary>
    public enum Owner { NoOne, ThisCopy, OtherCopy }

    /// <summary>Whether .acwrbackup files are set up, and for which copy of the app; and (Windows) whether ride-count thumbnails are on.</summary>
    public static (Owner Owner, bool Thumbnails) Status()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var classes = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes");
                if (classes?.OpenSubKey(Extension)?.GetValue("") as string != ProgId) return (Owner.NoOne, false);
                var cmd = classes.OpenSubKey(ProgId + @"\shell\open\command")?.GetValue("") as string;
                bool thumbs = classes.OpenSubKey($@"{Extension}\ShellEx\{IThumbnailProviderKey}")?.GetValue("") as string == ThumbnailClsid
                              && classes.OpenSubKey($@"CLSID\{ThumbnailClsid}\InprocServer32")?.GetValue("") is string dll && File.Exists(dll);
                return (cmd == $"{StartCommand} \"%1\"" ? Owner.ThisCopy : Owner.OtherCopy, thumbs);
            }
            if (OperatingSystem.IsLinux())
            {
                if (!File.Exists(DesktopFile) || !File.Exists(MimeFile)) return (Owner.NoOne, false);
                bool here = File.ReadAllLines(DesktopFile).Contains($"Exec={StartCommand} %f");
                return (here ? Owner.ThisCopy : Owner.OtherCopy, false);
            }
        }
        catch { /* treat as not set up */ }
        return (Owner.NoOne, false);
    }

    public static void Register()
    {
        try
        {
            RegisterOrThrow();
        }
        catch
        {
            // Never stop the app over this.
        }
    }

    /// <summary>Sets the file type up for this copy (for the Set up button, which reports errors).</summary>
    public static void RegisterOrThrow()
    {
        if (OperatingSystem.IsWindows()) RegisterWindows();
        else if (OperatingSystem.IsLinux()) RegisterLinux();
    }

    public static void Unregister()
    {
        try
        {
            if (OperatingSystem.IsWindows()) UnregisterWindows();
            else if (OperatingSystem.IsLinux()) UnregisterLinux();
        }
        catch { /* best effort */ }
    }

    // ---- Windows: HKCU\Software\Classes ----

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RegisterWindows()
    {
        if (StartCommand is not { } start) return;
        bool changed = false;
        using var classes = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes");
        changed |= Set(classes, Extension, "", ProgId);
        changed |= Set(classes, Extension, "Content Type", MimeType);
        changed |= Set(classes, ProgId, "", Description);
        changed |= Set(classes, ProgId + @"\DefaultIcon", "", AppFile("backup-file.ico"));
        changed |= Set(classes, ProgId + @"\shell\open\command", "", $"{start} \"%1\"");

        if (InstallHandlerCopy() is { } handler)
        {
            changed |= Set(classes, $@"CLSID\{ThumbnailClsid}", "", "Workload Ratio backup thumbnails");
            changed |= Set(classes, $@"CLSID\{ThumbnailClsid}\InprocServer32", "", handler);
            changed |= Set(classes, $@"CLSID\{ThumbnailClsid}\InprocServer32", "ThreadingModel", "Apartment");
            changed |= Set(classes, $@"{Extension}\ShellEx\{IThumbnailProviderKey}", "", ThumbnailClsid);
            // Show the picture as it is, without Explorer's photo-style frame.
            changed |= Set(classes, ProgId, "TypeOverlay", "");
            changed |= SetDword(classes, ProgId, "Treatment", 0);
        }
        if (changed) SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, 0, 0);
    }

    /// <summary>
    /// Explorer keeps the thumbnail DLL loaded, which would stop an update from replacing the app's folder. So the
    /// handler is registered from a copy in the data folder, named after its contents (each version gets its own
    /// file); copies from earlier versions are deleted once nothing has them open.
    /// </summary>
    private static string? InstallHandlerCopy()
    {
        var shipped = AppFile("AcwrThumbnails.dll");
        if (!File.Exists(shipped)) return null;
        var bytes = File.ReadAllBytes(shipped);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..12].ToLowerInvariant();
        var dir = Path.Combine(AppPaths.DataDir, "shell");
        Directory.CreateDirectory(dir);
        var copy = Path.Combine(dir, $"AcwrThumbnails-{hash}.dll");
        if (!File.Exists(copy)) File.WriteAllBytes(copy, bytes);
        foreach (var old in Directory.GetFiles(dir, "AcwrThumbnails-*.dll").Where(f => !string.Equals(f, copy, StringComparison.OrdinalIgnoreCase)))
        {
            try { File.Delete(old); } catch { /* still loaded by Explorer: next time */ }
        }
        return copy;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void UnregisterWindows()
    {
        using var classes = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes");
        classes.DeleteSubKeyTree(ProgId, throwOnMissingSubKey: false);
        classes.DeleteSubKeyTree($@"CLSID\{ThumbnailClsid}", throwOnMissingSubKey: false);
        using (var ext = classes.OpenSubKey(Extension, writable: false))
        {
            // Only remove the extension if it still points at us.
            if (ext?.GetValue("") as string == ProgId) classes.DeleteSubKeyTree(Extension, throwOnMissingSubKey: false);
        }
        SHChangeNotify(0x08000000, 0, 0, 0);
        try { Directory.Delete(Path.Combine(AppPaths.DataDir, "shell"), recursive: true); } catch { /* in use: harmless */ }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool Set(Microsoft.Win32.RegistryKey root, string path, string name, string value)
    {
        using var key = root.CreateSubKey(path);
        if (key.GetValue(name) as string == value) return false;
        key.SetValue(name, value);
        return true;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool SetDword(Microsoft.Win32.RegistryKey root, string path, string name, int value)
    {
        using var key = root.CreateSubKey(path);
        if (key.GetValue(name) is int v && v == value) return false;
        key.SetValue(name, value, Microsoft.Win32.RegistryValueKind.DWord);
        return true;
    }

    [LibraryImport("shell32.dll")]
    private static partial void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);

    // ---- Linux: freedesktop shared MIME info, icon theme and a .desktop entry ----

    private static string DataHome => Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } x
        ? x : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");

    private static string MimeFile => Path.Combine(DataHome, "mime", "packages", "acwrapp-backup.xml");
    private static string IconFile => Path.Combine(DataHome, "icons", "hicolor", "256x256", "mimetypes", "application-x-acwr-backup.png");
    private static string SvgIconFile => Path.Combine(DataHome, "icons", "hicolor", "scalable", "mimetypes", "application-x-acwr-backup.svg");
    private static string DesktopFile => Path.Combine(DataHome, "applications", "acwrapp.desktop");

    private static void RegisterLinux()
    {
        if (StartCommand is not { } start) return;
        bool mime = Write(MimeFile, $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <mime-info xmlns="http://www.freedesktop.org/standards/shared-mime-info">
              <mime-type type="{MimeType}">
                <comment>{Description}</comment>
                <glob pattern="*{Extension}"/>
                <icon name="application-x-acwr-backup"/>
              </mime-type>
            </mime-info>
            """);
        Copy(AppFile("backup-file.png"), IconFile);
        Copy(AppFile("backup-file.svg"), SvgIconFile);
        bool desktop = Write(DesktopFile, $"""
            [Desktop Entry]
            Type=Application
            Name=Workload Ratio
            Comment=Acute:chronic workload ratio from your Garmin workouts
            Exec={start} %f
            Icon={AppFile("logo.png")}
            Terminal=false
            Categories=Utility;Sports;
            MimeType={MimeType};
            """);
        if (mime) Run("update-mime-database", Path.Combine(DataHome, "mime"));
        if (desktop) Run("update-desktop-database", Path.Combine(DataHome, "applications"));
    }

    private static void UnregisterLinux()
    {
        foreach (var f in new[] { MimeFile, IconFile, SvgIconFile, DesktopFile }) if (File.Exists(f)) File.Delete(f);
        Run("update-mime-database", Path.Combine(DataHome, "mime"));
        Run("update-desktop-database", Path.Combine(DataHome, "applications"));
    }

    /// <summary>Writes the file if its content differs. True if it changed.</summary>
    private static bool Write(string path, string content)
    {
        if (File.Exists(path) && File.ReadAllText(path) == content) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return true;
    }

    private static void Copy(string from, string to)
    {
        if (!File.Exists(from)) return;
        if (File.Exists(to) && new FileInfo(to).Length == new FileInfo(from).Length) return;
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Copy(from, to, overwrite: true);
    }

    private static void Run(string tool, string arg)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(tool, $"\"{arg}\"") { UseShellExecute = false, CreateNoWindow = true });
            p?.WaitForExit(5000);
        }
        catch { /* tool not installed: the files still take effect on next login */ }
    }
}
