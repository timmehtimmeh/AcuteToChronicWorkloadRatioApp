using System.IO.Compression;

namespace AcwrApp.Core.Import;

/// <summary>
/// Reads one activity file of any kind the app understands: .fit, .gpx or .tcx (each optionally gzipped, as Strava
/// and some apps store them), or a .zip of FIT files from Garmin's Export Original.
/// </summary>
public static class ActivityFileReader
{
    private static readonly string[] Extensions = { ".fit", ".gpx", ".tcx" };

    /// <summary>Is this an activity file by its name (a Garmin zip counts; a Strava export zip is handled apart)?</summary>
    public static bool IsActivityFile(string path)
    {
        var name = Path.GetFileName(path);
        if (name.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)) name = name[..^3];
        return Extensions.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase))
               || name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<Workout> ReadFile(string path)
    {
        var name = Path.GetFileName(path);
        if (new FileInfo(path).Length > 512L * 1024 * 1024) throw new InvalidDataException("the file is too big");
        if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return FitImporter.ReadFile(path);

        var bytes = File.ReadAllBytes(path);
        if (name.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
        {
            bytes = Gunzip(bytes);
            name = name[..^3];
        }
        var ext = Path.GetExtension(name).ToLowerInvariant();
        IReadOnlyList<Workout> list = ext switch
        {
            ".fit" => FitImporter.Read(bytes, name),
            ".gpx" => GpsFileReader.ReadGpx(bytes) is { } g ? new[] { g } : Array.Empty<Workout>(),
            ".tcx" => GpsFileReader.ReadTcx(bytes) is { } t ? new[] { t } : Array.Empty<Workout>(),
            _ => throw new InvalidDataException("not a .fit, .gpx or .tcx file"),
        };
        foreach (var w in list.Where(w => w.Name.Length == 0 || w.Name == Path.GetFileNameWithoutExtension(name)))
            w.Name = FriendlyName(Path.GetFileNameWithoutExtension(name), w);
        return list;
    }

    /// <summary>
    /// The file's name, unless it's just a date and a device ("2026-12-10-070000-ELEMNT BOLT 1A2B-13-0", Zwift's
    /// "2026-12-06-18-30-00") or a number: then the kind of activity ("Road biking", "Virtual ride").
    /// </summary>
    public static string FriendlyName(string fileName, Workout w)
    {
        bool dateLike = fileName.Length >= 8 && char.IsDigit(fileName[0])
                        && System.Text.RegularExpressions.Regex.IsMatch(fileName, @"^\d{4}[-_]?\d{2}[-_]?\d{2}");
        bool number = System.Text.RegularExpressions.Regex.IsMatch(fileName, @"^\d+(_ACTIVITY)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return (dateLike || number) && w.TypeKey.Length > 0 ? w.TypeLabel : fileName;
    }

    private static byte[] Gunzip(byte[] raw)
    {
        using var gz = new GZipStream(new MemoryStream(raw), CompressionMode.Decompress);
        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        int n;
        while ((n = gz.Read(buffer, 0, buffer.Length)) > 0)
        {
            ms.Write(buffer, 0, n);
            if (ms.Length > FitImporter.MaxFitBytes) throw new InvalidDataException("the file is too big");
        }
        return ms.ToArray();
    }
}
