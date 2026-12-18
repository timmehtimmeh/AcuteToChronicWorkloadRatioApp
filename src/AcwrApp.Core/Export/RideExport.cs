using System.Globalization;
using System.Security;
using System.Text;

namespace AcwrApp.Core.Export;

/// <summary>
/// Writes one workout out as a file: its GPS track as GPX, or a CSV summary (the numbers, RPE, TSS, power bests and
/// notes). Exporting the original FIT file is done by downloading it from Garmin again, since the app doesn't keep it.
/// </summary>
public static class RideExport
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>The power bests the CSV lists, in seconds.</summary>
    public static readonly int[] BestDurations = { 5, 60, 300, 1200, 3600 };

    /// <summary>"2026-12-11 San Diego Road Cycling.gpx": safe on every system, no characters a file name can't have.</summary>
    public static string FileNameFor(Workout w, string extension)
    {
        static string Clean(string name)
        {
            var safe = new StringBuilder();
            foreach (var c in name)
                safe.Append(char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' ? c : ' ');
            return string.Join(' ', safe.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim('.', ' ');
        }
        var cleaned = Clean(w.Name);
        if (cleaned.Length == 0) cleaned = Clean(w.TypeLabel); // no name, or nothing usable in it
        if (cleaned.Length > 60) cleaned = cleaned[..60].TrimEnd();
        return $"{w.StartLocal:yyyy-MM-dd}{(cleaned.Length > 0 ? " " + cleaned : "")}.{extension.TrimStart('.')}";
    }

    /// <summary>
    /// The ride's GPS track as GPX 1.1. The app keeps the path without timestamps (simplified), so this is the route:
    /// fine for maps and route planners, but sites that want a recorded activity need the original FIT file.
    /// </summary>
    public static string ToGpx(Workout w, IReadOnlyList<GeoPoint> track)
    {
        var start = DateTime.SpecifyKind(w.StartLocal, DateTimeKind.Local).ToUniversalTime();
        var name = SecurityElement.Escape(w.Name.Length > 0 ? w.Name : w.TypeLabel);
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        sb.Append("<gpx version=\"1.1\" creator=\"Workload Ratio\" xmlns=\"http://www.topografix.com/GPX/1/1\">\n");
        sb.Append(Inv, $"  <metadata><name>{name}</name><time>{start:yyyy-MM-ddTHH:mm:ssZ}</time></metadata>\n");
        sb.Append(Inv, $"  <trk>\n    <name>{name}</name>\n    <type>{SecurityElement.Escape(w.TypeKey)}</type>\n    <trkseg>\n");
        foreach (var p in track)
            sb.Append(Inv, $"      <trkpt lat=\"{p.Lat:0.000000}\" lon=\"{p.Lon:0.000000}\" />\n");
        sb.Append("    </trkseg>\n  </trk>\n</gpx>\n");
        return sb.ToString();
    }

    public static readonly string[] CsvColumns =
    {
        "Date", "Start", "Name", "Type", "Source", "Duration", "Duration (s)", "Distance (km)",
        "RPE", "RPE from", "Session RPE load", "TSS", "TSS from", "Normalized power (W)", "Intensity factor",
        "Average power (W)", "Average heart rate", "Best 5 s (W)", "Best 1 min (W)", "Best 5 min (W)", "Best 20 min (W)",
        "Best 60 min (W)", "Garmin activity ID", "Strava activity ID", "Notes",
    };

    /// <summary>A CSV summary with a header row and one row per workout (the order given).</summary>
    public static string ToCsv(IEnumerable<Workout> workouts)
    {
        var sb = new StringBuilder();
        sb.Append(string.Join(",", CsvColumns.Select(Quote))).Append("\r\n");
        foreach (var w in workouts)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, Math.Round(w.DurationSeconds)));
            string rpeFrom = w.Rpe is not null ? "you" : w.GarminRpe is not null ? "watch" : w.StravaRpe is not null ? "Strava" : w.AutoRpe is not null ? "short workout" : "";
            string tssFrom = w.TssOverride is not null ? "you" : w.Tss is not null ? "Garmin or file" : w.EstimatedTss is not null ? "estimated" : "";
            var cells = new[]
            {
                w.StartLocal.ToString("yyyy-MM-dd", Inv), w.StartLocal.ToString("HH:mm", Inv), w.Name, w.TypeLabel,
                w.Source.ToString(), $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}", Num(w.DurationSeconds, "0"),
                Num(w.DistanceMeters / 1000, "0.00"), w.EffectiveRpe?.ToString(Inv) ?? "", rpeFrom, Num(w.SessionRpeLoad, "0"),
                Num(w.EffectiveTss, "0"), tssFrom, Num(w.NormalizedPower, "0"), Num(w.IntensityFactor, "0.00"),
                Num(w.AveragePower, "0"), Num(w.AverageHr, "0"),
            }.Concat(BestDurations.Select(d => Num(Best(w, d), "0")))
             .Concat(new[] { w.GarminActivityId?.ToString(Inv) ?? "", w.StravaActivityId?.ToString(Inv) ?? "", w.Notes });
            sb.Append(string.Join(",", cells.Select(Quote))).Append("\r\n");
        }
        return sb.ToString();
    }

    private static double? Best(Workout w, int seconds) =>
        w.PowerCurve is { } c && c.TryGetValue(seconds, out var watts) ? watts : null;

    private static string Num(double? v, string format) => v is { } d ? d.ToString(format, Inv) : "";

    private static string Quote(string s)
    {
        // A leading = + - @ would make a spreadsheet run the cell as a formula: keep it text.
        if (s.Length > 0 && "=+-@".Contains(s[0]) && !double.TryParse(s, NumberStyles.Float, Inv, out _)) s = "'" + s;
        return s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }
}
