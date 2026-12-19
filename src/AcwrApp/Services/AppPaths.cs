namespace AcwrApp.Services;

/// <summary>
/// Where the app keeps its files: <c>%LOCALAPPDATA%\WorkloadRatio</c> on Windows, <c>~/.local/share/AcwrApp</c> on
/// Linux, <c>~/Library/Application Support/AcwrApp</c> on macOS. Set <c>ACWRAPP_DATA_DIR</c> to use another folder.
/// </summary>
/// <remarks>
/// On Windows the installer puts the app itself in <c>%LOCALAPPDATA%\AcwrApp</c> and removes that whole folder when
/// it's uninstalled, so the data can't live there. Data from earlier versions that did keep it there is moved over
/// the first time this version starts.
/// </remarks>
public static class AppPaths
{
    public static string DataDir { get; } = ResolveDataDir();

    public static string WorkoutsFile => Path.Combine(DataDir, "workouts.json");
    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string GarminKeyFile => Path.Combine(DataDir, "garmin-api-key.dat");
    public static string TracksDir => Path.Combine(DataDir, "tracks");
    public static string TilesDir => Path.Combine(DataDir, "map-tiles");

    /// <summary>Where the window was, written just before restarting to install an update.</summary>
    public static string RestartWindowFile => Path.Combine(DataDir, "restart-window.json");

    /// <summary>The app's own files and folders (what's moved from the old Windows location).</summary>
    /// <remarks>A property, not a static field: <see cref="DataDir"/> is worked out (and the old data moved) while
    /// this class is still being initialised, before any static field declared after it has been set.</remarks>
    internal static string[] DataItems =>
        new[] { "workouts.json", "settings.json", "garmin-api-key.dat", "tracks", "map-tiles", "backups", "shell" };

    private static string ResolveDataDir()
    {
        var overrideDir = Environment.GetEnvironmentVariable("ACWRAPP_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(overrideDir)) return overrideDir;
        // ACWRAPP_TEST_LOCALAPPDATA (tests only): use this as %LOCALAPPDATA% with the Windows layout, on any system.
        var testRoot = Environment.GetEnvironmentVariable("ACWRAPP_TEST_LOCALAPPDATA");
        var local = !string.IsNullOrWhiteSpace(testRoot) ? testRoot
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
        if (!OperatingSystem.IsWindows() && string.IsNullOrWhiteSpace(testRoot)) return Path.Combine(local, "AcwrApp");

        var dir = Path.Combine(local, "WorkloadRatio");
        MoveOldData(Path.Combine(local, "AcwrApp"), dir);
        return dir;
    }

    /// <summary>Moves the app's files from <paramref name="from"/> to <paramref name="to"/>, unless the new place
    /// already has data. Anything that can't be moved stays where it was (and nothing is overwritten).</summary>
    internal static void MoveOldData(string from, string to)
    {
        try
        {
            if (!File.Exists(Path.Combine(from, "workouts.json")) || File.Exists(Path.Combine(to, "workouts.json"))) return;
            Directory.CreateDirectory(to);
            foreach (var name in DataItems)
            {
                var src = Path.Combine(from, name);
                var dst = Path.Combine(to, name);
                try
                {
                    if (File.Exists(src) && !File.Exists(dst)) File.Move(src, dst);
                    else if (Directory.Exists(src) && !Directory.Exists(dst)) Directory.Move(src, dst);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // e.g. a file in use: leave it, the rest still moves
                }
            }
        }
        catch
        {
            // Whatever went wrong, start anyway; anything not moved is still in the old folder.
        }
    }
}
