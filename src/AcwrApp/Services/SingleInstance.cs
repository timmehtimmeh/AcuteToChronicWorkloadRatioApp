namespace AcwrApp.Services;

/// <summary>
/// Keeps one copy of the app running. Starting it again while it's in the tray brings the existing window back
/// (through a small signal file in the data folder) instead of opening a second copy that would also send reminders.
/// </summary>
public static class SingleInstance
{
    private static Mutex? _mutex;
    private static FileSystemWatcher? _watcher;

    private static string SignalFile => Path.Combine(AppPaths.DataDir, "show-window.signal");

    public static bool TryClaim()
    {
        try
        {
            _mutex = new Mutex(initiallyOwned: true, @"Local\AcwrApp.SingleInstance", out bool created);
            return created;
        }
        catch
        {
            return true; // if the OS can't do named mutexes, don't block startup
        }
    }

    public static void SignalShow()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            File.WriteAllText(SignalFile, DateTime.UtcNow.ToString("O"));
        }
        catch { /* best effort */ }
    }

    /// <summary>Calls <paramref name="show"/> (on a background thread) whenever another copy asks for the window.</summary>
    public static void WatchForShowRequests(Action show)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            _watcher = new FileSystemWatcher(AppPaths.DataDir, Path.GetFileName(SignalFile))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime,
                EnableRaisingEvents = true,
            };
            _watcher.Created += (_, _) => show();
            _watcher.Changed += (_, _) => show();
        }
        catch { /* best effort */ }
    }
}
