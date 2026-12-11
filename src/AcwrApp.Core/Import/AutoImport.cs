using System.Text.Json;

namespace AcwrApp.Core.Import;

/// <summary>
/// The files an auto-import folder has already had read, each with the size and time it had then, so they aren't
/// read again (unless they change). Kept in auto-import.json in the data folder.
/// </summary>
public sealed class AutoImportLedger
{
    public sealed class Entry
    {
        public long Size { get; set; }
        public long ModifiedTicksUtc { get; set; }
        /// <summary>Why it couldn't be read, if it couldn't (it's tried again only if it changes).</summary>
        public string? Problem { get; set; }
    }

    private readonly Dictionary<string, Entry> _files;

    public AutoImportLedger() => _files = new(PathComparer);

    private AutoImportLedger(Dictionary<string, Entry> files) => _files = new(files, PathComparer);

    private static StringComparer PathComparer => OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    public int Count => _files.Count;

    public static AutoImportLedger Load(string path)
    {
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(path)) is { } d)
                return new AutoImportLedger(d);
        }
        catch (Exception) { /* a damaged ledger: files are read again, and merging matches them up */ }
        return new AutoImportLedger();
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_files));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Not read yet, or changed since it was.</summary>
    public bool IsNew(string path, long size, DateTime modifiedUtc) =>
        !_files.TryGetValue(path, out var e) || e.Size != size || e.ModifiedTicksUtc != modifiedUtc.Ticks;

    public void Mark(string path, long size, DateTime modifiedUtc, string? problem = null) =>
        _files[path] = new Entry { Size = size, ModifiedTicksUtc = modifiedUtc.Ticks, Problem = problem };

    /// <summary>Forgets the files in a folder (it was removed from the list, so adding it back reads them again).</summary>
    public void ForgetFolder(string folder)
    {
        var prefix = Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar;
        foreach (var k in _files.Keys.Where(k => k.StartsWith(prefix, PathComparer == StringComparer.Ordinal
                     ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)).ToList())
            _files.Remove(k);
    }
}

/// <summary>What a look through the auto-import folders found.</summary>
public sealed record AutoImportScan(
    IReadOnlyList<AutoImportScan.Item> Files,
    IReadOnlyList<AutoImportScan.Item> StravaExports,
    int Waiting,
    IReadOnlyDictionary<string, int> FilesPerFolder,
    IReadOnlyList<string> Missing)
{
    /// <param name="Path">The file (or, for an unzipped Strava export, its folder).</param>
    /// <param name="Size">Size and time as the ledger records them (for a Strava folder: its activities.csv's).</param>
    public sealed record Item(string Path, long Size, DateTime ModifiedUtc);
}

/// <summary>
/// Looks through auto-import folders (and their subfolders) for activity files that haven't been read yet. A file
/// still being written (changed in the last <c>settle</c>, or Zwift's inProgressActivity.fit) is left for later.
/// Strava exports (a zip, or an unzipped folder) are listed apart, to be read as a whole.
/// </summary>
public static class AutoImportScanner
{
    public const int MaxDepth = 6;

    public static AutoImportScan Scan(IEnumerable<string> folders, AutoImportLedger ledger, DateTime nowUtc, TimeSpan settle)
    {
        var files = new List<AutoImportScan.Item>();
        var strava = new List<AutoImportScan.Item>();
        var perFolder = new Dictionary<string, int>();
        var missing = new List<string>();
        int waiting = 0;

        foreach (var folder in folders.Distinct())
        {
            if (!Directory.Exists(folder)) { missing.Add(folder); continue; }
            int count = 0;
            Walk(folder, 0);
            perFolder[folder] = count;

            void Walk(string dir, int depth)
            {
                // An unzipped Strava export: read as a whole (its activities.csv has the names and efforts).
                if (File.Exists(Path.Combine(dir, "activities.csv")) && Directory.Exists(Path.Combine(dir, "activities")))
                {
                    var csv = new FileInfo(Path.Combine(dir, "activities.csv"));
                    count++;
                    if (ledger.IsNew(dir, csv.Length, csv.LastWriteTimeUtc)) strava.Add(new(dir, csv.Length, csv.LastWriteTimeUtc));
                    return;
                }
                IEnumerable<string> entries;
                try { entries = Directory.EnumerateFiles(dir).ToList(); }
                catch (Exception) { return; } // no permission: skip it
                foreach (var f in entries)
                {
                    if (!ActivityFileReader.IsActivityFile(f)) continue;
                    var name = Path.GetFileName(f);
                    if (name.StartsWith('.') || name.StartsWith("inProgressActivity", StringComparison.OrdinalIgnoreCase)) continue;
                    FileInfo info;
                    try { info = new FileInfo(f); } catch (Exception) { continue; }
                    count++;
                    if (!ledger.IsNew(f, info.Length, info.LastWriteTimeUtc)) continue;
                    if (nowUtc - info.LastWriteTimeUtc < settle || info.Length == 0) { waiting++; continue; }
                    var item = new AutoImportScan.Item(f, info.Length, info.LastWriteTimeUtc);
                    if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && StravaArchive.IsArchive(f)) strava.Add(item);
                    else files.Add(item);
                }
                if (depth >= MaxDepth) return;
                IEnumerable<string> subs;
                try { subs = Directory.EnumerateDirectories(dir).ToList(); }
                catch (Exception) { return; }
                foreach (var sub in subs)
                {
                    var n = Path.GetFileName(sub);
                    if (n.StartsWith('.') || n.Equals("node_modules", StringComparison.OrdinalIgnoreCase)) continue; // .dropbox.cache etc.
                    Walk(sub, depth + 1);
                }
            }
        }
        return new AutoImportScan(files, strava, waiting, perFolder, missing);
    }

    /// <summary>Folders on this computer where apps put activity files, that exist (for one-click adding).</summary>
    public static IReadOnlyList<(string Label, string Path)> Suggestions()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var candidates = new List<(string, string)>();
        if (Path.IsPathRooted(docs))
        {
            candidates.Add(("Zwift", Path.Combine(docs, "Zwift", "Activities")));
            candidates.Add(("MyWhoosh", Path.Combine(docs, "MyWhoosh", "Activities")));
        }
        if (Path.IsPathRooted(home))
        {
            candidates.Add(("Wahoo (Dropbox)", Path.Combine(home, "Dropbox", "Apps", "WahooFitness")));
            candidates.Add(("Wahoo (Dropbox)", Path.Combine(home, "Dropbox", "Apps", "Wahoo Fitness")));
        }
        return candidates.Where(c => Directory.Exists(c.Item2)).ToList();
    }
}
