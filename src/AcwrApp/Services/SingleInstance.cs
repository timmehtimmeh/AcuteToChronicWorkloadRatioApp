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

    /// <summary>Asks the running copy to show its window, and to open <paramref name="file"/> if given.</summary>
    public static void SignalShow(string? file = null)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            File.WriteAllText(SignalFile, DateTime.UtcNow.ToString("O") + "\n" + (file ?? ""));
        }
        catch { /* best effort */ }
    }

    /// <summary>
    /// Calls <paramref name="show"/> (on a background thread) whenever another copy asks for the window, with the
    /// file it was asked to open (or null).
    /// </summary>
    public static void WatchForShowRequests(Action<string?> show)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            _watcher = new FileSystemWatcher(AppPaths.DataDir, Path.GetFileName(SignalFile))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime,
                EnableRaisingEvents = true,
            };
            // Created and Changed can both fire for one write: only act on each request once.
            string? last = null;
            void Handle()
            {
                var text = ReadSignal();
                if (text == null || text == last) return;
                last = text;
                var lines = text.Split('\n', 2);
                show(lines.Length > 1 && lines[1].Trim().Length > 0 ? lines[1].Trim() : null);
            }
            _watcher.Created += (_, _) => Handle();
            _watcher.Changed += (_, _) => Handle();
        }
        catch { /* best effort */ }
    }

    private static string? ReadSignal()
    {
        for (int i = 0; i < 5; i++)
        {
            try { return File.ReadAllText(SignalFile); }
            catch (IOException) { Thread.Sleep(50); } // still being written
            catch { return null; }
        }
        return null;
    }
}
