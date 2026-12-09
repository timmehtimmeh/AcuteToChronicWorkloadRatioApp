namespace AcwrApp.Services;

/// <summary>
/// Where the app keeps its files: <c>%LOCALAPPDATA%\AcwrApp</c> on Windows, <c>~/.local/share/AcwrApp</c> on Linux,
/// <c>~/Library/Application Support/AcwrApp</c> on macOS. Set <c>ACWRAPP_DATA_DIR</c> to use another folder.
/// </summary>
public static class AppPaths
{
    public static string DataDir { get; } = ResolveDataDir();

    public static string WorkoutsFile => Path.Combine(DataDir, "workouts.json");
    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string GarminKeyFile => Path.Combine(DataDir, "garmin-api-key.dat");
    public static string TracksDir => Path.Combine(DataDir, "tracks");
    public static string TilesDir => Path.Combine(DataDir, "map-tiles");

    private static string ResolveDataDir()
    {
        var overrideDir = Environment.GetEnvironmentVariable("ACWRAPP_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(overrideDir)) return overrideDir;
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
            "AcwrApp");
    }
}
