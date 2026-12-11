using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive;
using AcwrApp.Core;
using AcwrApp.Core.Import;
using Avalonia.Threading;
using ReactiveUI;

namespace AcwrApp.ViewModels;

/// <summary>One folder in Settings → Your data → Auto-import folders.</summary>
public sealed class AutoImportFolderViewModel : ReactiveObject
{
    private string _status = "";

    public AutoImportFolderViewModel(string path, Action<AutoImportFolderViewModel> remove)
    {
        Path = path;
        RemoveCommand = ReactiveCommand.Create(() => remove(this));
    }

    public string Path { get; }
    public string Status { get => _status; set => this.RaiseAndSetIfChanged(ref _status, value); }
    public ReactiveCommand<Unit, Unit> RemoveCommand { get; }
}

/// <summary>A folder found on this computer that apps put activity files in (Zwift's, say), not added yet.</summary>
public sealed record AutoImportSuggestion(string Label, string Path, ReactiveCommand<Unit, Unit> AddCommand);

/// <summary>
/// Auto-import folders: new activity files (.fit, .gpx, .tcx, gzipped or not, and Strava exports) that turn up in
/// them are imported by themselves. The folders are looked through shortly after the app starts, a few seconds after
/// anything in them changes, and every 15 minutes in case a change was missed (network and cloud-synced folders don't
/// always say). Files already read are remembered (auto-import.json) and only read again if they change.
/// </summary>
public sealed class AutoImportViewModel : ReactiveObject, IDisposable
{
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Backstop = TimeSpan.FromMinutes(15);

    private readonly MainWindowViewModel _main;
    private readonly AppSettings _settings;
    private readonly string? _ledgerPath;
    private readonly AutoImportLedger _ledger;
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly DispatcherTimer _debounce, _backstop;
    private bool _scanning, _scanAgain, _started;
    private string _statusText = "";

    public AutoImportViewModel(MainWindowViewModel main, AppSettings settings, string? ledgerPath)
    {
        _main = main;
        _settings = settings;
        _ledgerPath = ledgerPath;
        _ledger = ledgerPath != null ? AutoImportLedger.Load(ledgerPath) : new AutoImportLedger();
        foreach (var f in settings.AutoImportFolders) Folders.Add(new AutoImportFolderViewModel(f, Remove));
        _debounce = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _debounce.Tick += (_, _) => { _debounce.Stop(); _ = ScanAsync(); };
        _backstop = new DispatcherTimer { Interval = Backstop };
        _backstop.Tick += (_, _) => _ = ScanAsync();
        ImportNowCommand = ReactiveCommand.CreateFromTask(() => ScanAsync());
        RefreshSuggestions();
    }

    public ObservableCollection<AutoImportFolderViewModel> Folders { get; } = new();
    public ObservableCollection<AutoImportSuggestion> Suggestions { get; } = new();
    public bool HasFolders => Folders.Count > 0;
    public bool HasSuggestions => Suggestions.Count > 0;
    public ReactiveCommand<Unit, Unit> ImportNowCommand { get; }

    /// <summary>When the folders were last looked through and what came of it.</summary>
    public string StatusText { get => _statusText; private set => this.RaiseAndSetIfChanged(ref _statusText, value); }

    /// <summary>Starts watching (after the app has started), and looks through the folders shortly after.</summary>
    public void Start(TimeSpan firstScanAfter)
    {
        _started = true;
        RewatchAll();
        _backstop.Start();
        if (Folders.Count > 0) DispatcherTimer.RunOnce(() => _ = ScanAsync(), firstScanAfter);
    }

    /// <summary>Adds a folder and imports what's in it.</summary>
    public async Task AddAsync(string path)
    {
        path = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));
        if (Folders.Any(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase)))
        {
            StatusText = $"{path} is already in the list.";
            return;
        }
        if (Folders.Any(f => path.StartsWith(f.Path + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
        {
            StatusText = $"{path} is inside a folder that's already in the list, so its files are already imported.";
            return;
        }
        Folders.Add(new AutoImportFolderViewModel(path, Remove));
        Save();
        await ScanAsync();
    }

    private void Remove(AutoImportFolderViewModel f)
    {
        Folders.Remove(f);
        lock (_ledger) _ledger.ForgetFolder(f.Path);
        SaveLedger();
        Save();
        StatusText = $"Stopped importing from {f.Path}. What it already imported stays.";
    }

    private void Save()
    {
        _settings.AutoImportFolders = Folders.Select(f => f.Path).ToList();
        _main.SaveSettings();
        RefreshSuggestions();
        this.RaisePropertyChanged(nameof(HasFolders));
        if (_started) RewatchAll();
    }

    private void RefreshSuggestions()
    {
        Suggestions.Clear();
        foreach (var (label, path) in AutoImportScanner.Suggestions())
        {
            if (Folders.Any(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase))) continue;
            Suggestions.Add(new AutoImportSuggestion(label, path, ReactiveCommand.CreateFromTask(() => AddAsync(path))));
        }
        this.RaisePropertyChanged(nameof(HasSuggestions));
    }

    private void RewatchAll()
    {
        foreach (var w in _watchers) w.Dispose();
        _watchers.Clear();
        foreach (var f in Folders)
        {
            if (!Directory.Exists(f.Path)) continue;
            try
            {
                var w = new FileSystemWatcher(f.Path) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.DirectoryName };
                FileSystemEventHandler changed = (_, _) => Dispatcher.UIThread.Post(Poke);
                w.Created += changed;
                w.Changed += changed;
                w.Renamed += (_, _) => Dispatcher.UIThread.Post(Poke);
                w.EnableRaisingEvents = true;
                _watchers.Add(w);
            }
            catch (Exception) { /* can't watch it (some network drives): the 15-minute look-through still finds files */ }
        }
    }

    /// <summary>Something changed in a folder: look through them a few seconds after it goes quiet.</summary>
    private void Poke()
    {
        _debounce.Stop();
        _debounce.Start();
    }

    /// <summary>Looks through the folders and imports what's new. Only one look-through runs at a time.</summary>
    public async Task ScanAsync()
    {
        if (Folders.Count == 0) { StatusText = ""; return; }
        if (_scanning) { _scanAgain = true; return; }
        _scanning = true;
        try
        {
            do
            {
                _scanAgain = false;
                await ScanOnceAsync();
            } while (_scanAgain);
        }
        finally
        {
            _scanning = false;
        }
    }

    private async Task ScanOnceAsync()
    {
        var folders = Folders.Select(f => f.Path).ToList();
        var options = new StravaImportOptions(_settings.GarminRidesOnly, _settings.GarminSkipVirtual);
        var progress = new Progress<string>(s => StatusText = s);
        var (scan, workouts, readCount, problems) = await Task.Run(() =>
        {
            AutoImportScan found;
            lock (_ledger) found = AutoImportScanner.Scan(folders, _ledger, DateTime.UtcNow, Settle);
            var all = new List<Workout>();
            var trouble = new List<string>();
            int total = found.Files.Count + found.StravaExports.Count, done = 0;
            // Files are independent: read them in parallel.
            var results = new (IReadOnlyList<Workout>? W, string? Problem)[found.Files.Count];
            Parallel.For(0, found.Files.Count, i =>
            {
                try { results[i] = (ActivityFileReader.ReadFile(found.Files[i].Path), null); }
                catch (Exception ex) { results[i] = (null, ex.Message); }
                int d = Interlocked.Increment(ref done);
                if (total > 20 && d % 25 == 0) ((IProgress<string>)progress).Report($"Auto-import: reading {d:#,0} of {total:#,0} files…");
            });
            lock (_ledger)
            {
                for (int i = 0; i < found.Files.Count; i++)
                {
                    var item = found.Files[i];
                    var (w, problem) = results[i];
                    if (w is { Count: > 0 }) all.AddRange(w);
                    else problem ??= "no activity in it";
                    if (problem != null) trouble.Add($"{System.IO.Path.GetFileName(item.Path)}: {problem}");
                    _ledger.Mark(item.Path, item.Size, item.ModifiedUtc, problem);
                }
            }
            foreach (var x in found.StravaExports)
            {
                string? problem = null;
                try
                {
                    using var archive = StravaArchive.Open(x.Path);
                    var r = StravaArchiveImporter.Read(archive, options);
                    all.AddRange(r.Workouts);
                }
                catch (Exception ex)
                {
                    problem = ex.Message;
                    trouble.Add($"{System.IO.Path.GetFileName(x.Path)}: {problem}");
                }
                lock (_ledger) _ledger.Mark(x.Path, x.Size, x.ModifiedUtc, problem);
            }
            return (found, all, total, trouble);
        });

        // Back on the UI thread: put them in.
        foreach (var f in Folders)
            f.Status = scan.Missing.Contains(f.Path) ? "Not found (a disconnected drive?)"
                : scan.FilesPerFolder.TryGetValue(f.Path, out var n) ? $"{n:#,0} activity file{(n == 1 ? "" : "s")}" : "";
        var time = DateTime.Now.ToString("t", CultureInfo.CurrentCulture);
        var merged = workouts.Count > 0 ? _main.ApplyAutoImport(workouts) : null;
        if (readCount > 0) SaveLedger();
        var s = $"Checked at {time}: ";
        if (merged is { } m && (m.Added > 0 || m.Updated > 0))
            s += $"{m.Added:#,0} new workout{(m.Added == 1 ? "" : "s")}" + (m.Updated > 0 ? $", {m.Updated:#,0} matched ones already here" : "") + ".";
        else s += readCount > 0 ? "nothing new in the files read." : "nothing new.";
        if (scan.Waiting > 0) s += $" {scan.Waiting} still being written; they'll come in once finished.";
        if (problems.Count > 0) s += $" {problems.Count} couldn't be read ({problems[0]}{(problems.Count > 1 ? "…" : "")}).";
        StatusText = s;
        if (scan.Waiting > 0) DispatcherTimer.RunOnce(Poke, Settle + TimeSpan.FromSeconds(2));
    }

    private void SaveLedger()
    {
        if (_ledgerPath == null) return;
        try { lock (_ledger) _ledger.Save(_ledgerPath); }
        catch (Exception) { /* not saved: files are read again next time and matched up, so nothing doubles */ }
    }

    public void Dispose()
    {
        foreach (var w in _watchers) w.Dispose();
        _watchers.Clear();
        _debounce.Stop();
        _backstop.Stop();
    }
}
