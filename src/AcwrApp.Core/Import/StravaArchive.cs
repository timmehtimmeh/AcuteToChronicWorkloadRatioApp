using System.Globalization;
using System.IO.Compression;

namespace AcwrApp.Core.Import;

/// <summary>One row of activities.csv in a Strava export.</summary>
public sealed record StravaActivity(
    long? Id, DateTime StartUtc, string Name, string Type, string Description,
    double? ElapsedSeconds, double? MovingSeconds, double? DistanceMeters,
    double? AverageHr, double? AverageWatts, double? WeightedWatts, int? Rpe, string? FileName);

/// <summary>
/// Strava's "Download your data" export: the zip as it arrives, or the folder it unzips to (the export's own folder,
/// or one with it inside). Holds activities.csv and an activities folder of .fit / .gpx / .tcx files (some gzipped).
/// </summary>
public sealed class StravaArchive : IDisposable
{
    public const long MaxFileBytes = FitImporter.MaxFitBytes;

    private readonly ZipArchive? _zip;
    private readonly Dictionary<string, ZipArchiveEntry>? _entries;
    private readonly string _root; // folder path, or the prefix inside the zip ("" or "export_123/")

    private StravaArchive(ZipArchive? zip, Dictionary<string, ZipArchiveEntry>? entries, string root)
    {
        _zip = zip;
        _entries = entries;
        _root = root;
    }

    /// <summary>Where it came from: the zip file or the folder.</summary>
    public string SourcePath { get; private init; } = "";

    public bool IsZip => _zip != null;

    /// <summary>Is this a Strava export (a zip or folder with activities.csv, or with an activities folder of files)?</summary>
    public static bool IsArchive(string path)
    {
        try
        {
            if (Directory.Exists(path)) return FindRootFolder(path) != null;
            if (!File.Exists(path) || !path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return false;
            using var zip = ZipFile.OpenRead(path);
            return FindRootInZip(zip.Entries.Select(e => e.FullName)) != null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static StravaArchive Open(string path)
    {
        if (Directory.Exists(path))
        {
            var root = FindRootFolder(path)
                ?? throw new InvalidDataException("That folder isn't a Strava export: it has no activities.csv or activities folder.");
            return new StravaArchive(null, null, root) { SourcePath = path };
        }
        var zip = ZipFile.OpenRead(path);
        try
        {
            var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in zip.Entries) entries[e.FullName.Replace('\\', '/')] = e;
            var prefix = FindRootInZip(entries.Keys)
                ?? throw new InvalidDataException("That zip isn't a Strava export: it has no activities.csv or activities folder.");
            return new StravaArchive(zip, entries, prefix) { SourcePath = path };
        }
        catch
        {
            zip.Dispose();
            throw;
        }
    }

    /// <summary>The folder holding activities.csv (or an activities folder): this one or one inside it.</summary>
    private static string? FindRootFolder(string path)
    {
        static bool IsRoot(string p) => File.Exists(Path.Combine(p, "activities.csv"))
            || (Directory.Exists(Path.Combine(p, "activities")) && File.Exists(Path.Combine(p, "profile.csv")));
        if (IsRoot(path)) return path;
        foreach (var sub in Directory.EnumerateDirectories(path))
            if (IsRoot(sub)) return sub;
        return null;
    }

    private static string? FindRootInZip(IEnumerable<string> names)
    {
        string? best = null;
        foreach (var raw in names)
        {
            var n = raw.Replace('\\', '/');
            string? prefix = null;
            if (n.EndsWith("activities.csv", StringComparison.OrdinalIgnoreCase)
                && (n.Length == "activities.csv".Length || n[^("activities.csv".Length + 1)] == '/'))
                prefix = n[..^"activities.csv".Length];
            else if (n.Contains("activities/", StringComparison.OrdinalIgnoreCase) && n.EndsWith("profile.csv", StringComparison.OrdinalIgnoreCase))
                prefix = n[..^"profile.csv".Length];
            if (prefix != null && prefix.Count(c => c == '/') <= 1 && (best == null || prefix.Length < best.Length)) best = prefix;
        }
        return best;
    }

    public bool HasActivitiesCsv => ReadText("activities.csv") != null;

    /// <summary>A text file at the top of the export, or null if there isn't one.</summary>
    public string? ReadText(string relative)
    {
        var bytes = ReadRaw(relative, 256L * 1024 * 1024);
        return bytes is null ? null : System.Text.Encoding.UTF8.GetString(bytes);
    }

    /// <summary>The paths (relative to the export, with '/') of every file in its activities folder.</summary>
    public IReadOnlyList<string> ActivityFiles()
    {
        if (_entries != null)
        {
            var start = _root + "activities/";
            return _entries.Keys.Where(k => k.StartsWith(start, StringComparison.OrdinalIgnoreCase) && !k.EndsWith('/'))
                .Select(k => k[_root.Length..]).OrderBy(k => k, StringComparer.Ordinal).ToList();
        }
        var dir = Path.Combine(_root, "activities");
        if (!Directory.Exists(dir)) return Array.Empty<string>();
        return Directory.EnumerateFiles(dir).Select(f => "activities/" + Path.GetFileName(f)).OrderBy(k => k, StringComparer.Ordinal).ToList();
    }

    /// <summary>An activity file's contents, un-gzipped (".fit.gz" → the FIT bytes). Null if it isn't there.</summary>
    public byte[]? ReadActivityFile(string relative)
    {
        var raw = ReadRaw(relative, MaxFileBytes);
        if (raw is null) return null;
        if (!relative.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)) return raw;
        using var gz = new GZipStream(new MemoryStream(raw), CompressionMode.Decompress);
        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        int n;
        while ((n = gz.Read(buffer, 0, buffer.Length)) > 0)
        {
            ms.Write(buffer, 0, n);
            if (ms.Length > MaxFileBytes) throw new InvalidDataException("the file is too big");
        }
        return ms.ToArray();
    }

    private byte[]? ReadRaw(string relative, long max)
    {
        relative = relative.Replace('\\', '/').TrimStart('/');
        if (_entries != null)
        {
            if (!_entries.TryGetValue(_root + relative, out var e)) return null;
            if (e.Length > max) throw new InvalidDataException("the file is too big");
            using var s = e.Open();
            using var ms = new MemoryStream((int)Math.Max(0, e.Length));
            s.CopyTo(ms);
            return ms.ToArray();
        }
        var full = Path.GetFullPath(Path.Combine(_root, relative));
        // Stay inside the export folder (a file name in the CSV can't point anywhere else).
        var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_root)) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) return null;
        if (new FileInfo(full).Length > max) throw new InvalidDataException("the file is too big");
        return File.ReadAllBytes(full);
    }

    public void Dispose() => _zip?.Dispose();

    // ---- activities.csv ----

    /// <summary>
    /// The rows of activities.csv. Empty if there's no CSV or its columns aren't the English ones Strava writes (then
    /// the files are read on their own). The CSV has some column names twice ("Elapsed Time", "Distance"): the
    /// second ones are in seconds and metres whatever units the account uses.
    /// </summary>
    public IReadOnlyList<StravaActivity> ReadActivities()
    {
        var text = ReadText("activities.csv");
        if (text is null) return Array.Empty<StravaActivity>();
        var rows = CsvImporter.ParseRows(text.TrimStart('﻿'));
        if (rows.Count < 2) return Array.Empty<StravaActivity>();
        var header = rows[0].Select(h => h.Trim().ToLowerInvariant()).ToList();
        int First(string n) => header.IndexOf(n);
        int Last(string n) => header.LastIndexOf(n);

        int id = First("activity id"), date = First("activity date"), name = First("activity name"), type = First("activity type");
        if (date < 0 || type < 0) return Array.Empty<StravaActivity>();
        int desc = First("activity description"), file = First("filename");
        int elapsed = Last("elapsed time"), moving = Last("moving time");
        int distFirst = First("distance"), distLast = Last("distance");
        int hr = First("average heart rate"), watts = First("average watts"), weighted = First("weighted average power");
        int rpe = First("perceived exertion");

        var list = new List<StravaActivity>();
        foreach (var row in rows.Skip(1))
        {
            string Cell(int i) => i >= 0 && i < row.Count ? row[i].Trim() : "";
            if (!TryParseDate(Cell(date), out var startUtc)) continue;
            double? distance = distLast >= 0 && distLast != distFirst ? Number(Cell(distLast))
                : Number(Cell(distFirst)) is { } km ? km * 1000 : null; // only one Distance column: it's in km
            list.Add(new StravaActivity(
                long.TryParse(Cell(id), NumberStyles.None, CultureInfo.InvariantCulture, out var i64) ? i64 : null,
                startUtc, Cell(name), Cell(type), Cell(desc),
                Number(Cell(elapsed)), Number(Cell(moving)), distance > 0 ? distance : null,
                Number(Cell(hr)), Number(Cell(watts)), Number(Cell(weighted)),
                Number(Cell(rpe)) is { } r && r >= 1 ? (int)Math.Clamp(Math.Round(r), 1, 10) : null,
                Cell(file) is { Length: > 0 } f ? f : null));
        }
        return list;
    }

    private static double? Number(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d > 0 ? d : null;

    private static readonly string[] DateFormats =
    {
        "MMM d, yyyy, h:mm:ss tt", "MMM d, yyyy h:mm:ss tt", "MMM dd, yyyy, h:mm:ss tt",
        "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ssZ", "yyyy-MM-dd'T'HH:mm:ss",
    };

    /// <summary>Strava writes activity dates in UTC, e.g. "Jul 4, 2026, 1:20:13 PM".</summary>
    public static bool TryParseDate(string s, out DateTime utc)
    {
        s = s.Replace(' ', ' ').Replace(' ', ' ').Trim();
        const DateTimeStyles styles = DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal | DateTimeStyles.AllowWhiteSpaces;
        if (DateTime.TryParseExact(s, DateFormats, CultureInfo.InvariantCulture, styles, out utc)
            || DateTime.TryParse(s, CultureInfo.InvariantCulture, styles, out utc))
        {
            utc = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
            return true;
        }
        return false;
    }
}
