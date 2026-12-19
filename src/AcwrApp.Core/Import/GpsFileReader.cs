using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace AcwrApp.Core.Import;

/// <summary>
/// Reads GPX and TCX activity files (as Strava, and many other apps, export them): the GPS track, power, heart rate,
/// start time and duration. Times in these files are UTC; the start is turned into local time with
/// <paramref name="toLocal"/> (the computer's time zone unless told otherwise).
/// </summary>
public static class GpsFileReader
{
    public static Workout? ReadGpx(byte[] bytes, Func<DateTime, DateTime>? toLocal = null) =>
        Read(Load(bytes), toLocal, gpx: true);

    public static Workout? ReadTcx(byte[] bytes, Func<DateTime, DateTime>? toLocal = null) =>
        Read(Load(bytes), toLocal, gpx: false);

    private static XDocument Load(byte[] bytes)
    {
        // Strava's TCX files are known to start with spaces before the XML declaration, which XML readers refuse.
        int i = 0;
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) i = 3;
        while (i < bytes.Length && bytes[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') i++;
        using var ms = new MemoryStream(bytes, i, bytes.Length - i);
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        using var reader = XmlReader.Create(ms, settings);
        return XDocument.Load(reader);
    }

    private sealed record Point(DateTime? Time, double? Lat, double? Lon, double? Watts, double? Hr);

    private static Workout? Read(XDocument doc, Func<DateTime, DateTime>? toLocal, bool gpx)
    {
        var points = new List<Point>();
        double? distance = null, timerSeconds = null;
        string name = "", sport = "";
        foreach (var el in doc.Descendants())
        {
            var local = el.Name.LocalName;
            if (gpx && local == "trkpt")
            {
                points.Add(new Point(Time(el), Attr(el, "lat"), Attr(el, "lon"), Child(el, "power", "PowerInWatts", "Watts"),
                    Child(el, "hr", "HeartRate")));
            }
            else if (!gpx && local == "Trackpoint")
            {
                var pos = el.Elements().FirstOrDefault(e => e.Name.LocalName == "Position");
                points.Add(new Point(Time(el), pos is null ? null : Child(pos, "LatitudeDegrees"),
                    pos is null ? null : Child(pos, "LongitudeDegrees"), Child(el, "Watts"),
                    el.Elements().FirstOrDefault(e => e.Name.LocalName == "HeartRateBpm") is { } hr ? Child(hr, "Value") : null));
            }
            else if (!gpx && local == "Lap")
            {
                // A lap's own totals (not its trackpoints'): add them up for the whole activity.
                if (Own(el, "TotalTimeSeconds") is { } t) timerSeconds = (timerSeconds ?? 0) + t;
                if (Own(el, "DistanceMeters") is { } d) distance = (distance ?? 0) + d;
            }
            else if (!gpx && local == "Activity" && el.Attribute("Sport")?.Value is { } sp) sport = sp;
            else if (gpx && local == "trk")
            {
                if (el.Elements().FirstOrDefault(e => e.Name.LocalName == "name")?.Value is { Length: > 0 } n) name = n.Trim();
                if (el.Elements().FirstOrDefault(e => e.Name.LocalName == "type")?.Value is { Length: > 0 } ty) sport = ty.Trim();
            }
        }

        var timed = points.Where(p => p.Time is not null).ToList();
        if (timed.Count == 0) return null;
        var startUtc = timed.Min(p => p.Time!.Value);
        var endUtc = timed.Max(p => p.Time!.Value);
        toLocal ??= utc => DateTime.SpecifyKind(DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime(), DateTimeKind.Unspecified);

        var track = Track.Clean(timed.Where(p => p.Lat is not null && p.Lon is not null)
            .Select(p => (p.Time!.Value, new GeoPoint(p.Lat!.Value, p.Lon!.Value))).ToList());
        var simplified = track.Count > 1 ? Track.Simplify(track) : null;

        var power = timed.Where(p => p.Watts is not null).Select(p => (p.Time!.Value, p.Watts!.Value)).ToList();
        Dictionary<int, double>? curve = null;
        double? np = null, avgPower = null;
        if (power.Count > 0 && power.Any(p => p.Item2 > 0))
        {
            np = TssEstimator.NormalizedPower(power);
            avgPower = power.Average(p => p.Item2) is var a and > 0 ? a : null;
            curve = PowerCurve.FromSamples(power);
        }
        var hrs = timed.Where(p => p.Hr is > 0).Select(p => p.Hr!.Value).ToList();
        var hrHist = HeartRateTss.Histogram(timed.Where(p => p.Hr is > 0).Select(p => (p.Time!.Value, p.Hr!.Value)).ToList());

        return new Workout
        {
            Source = WorkoutSource.GpsFile,
            StartLocal = toLocal(startUtc),
            Name = name,
            TypeKey = sport.Length > 0 ? StravaArchiveImporter.TypeKeyFor(sport) : "",
            DurationSeconds = timerSeconds ?? (endUtc - startUtc).TotalSeconds,
            DistanceMeters = distance ?? (track.Count > 1 ? Track.LengthMeters(track) : null),
            AverageHr = hrs.Count > 0 ? hrs.Average() : null,
            AveragePower = avgPower,
            NormalizedPower = np,
            PowerCurve = curve,
            PowerDataFetched = true,
            PendingTrack = simplified,
            HasGps = simplified is { Count: > 1 },
            TrackFetched = true,
            HrHistogram = hrHist,
            HrDataFetched = true,
        };
    }

    private static DateTime? Time(XElement el)
    {
        var t = el.Elements().FirstOrDefault(e => e.Name.LocalName is "time" or "Time")?.Value;
        return t is not null && DateTime.TryParse(t, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : null;
    }

    private static double? Attr(XElement el, string name) =>
        el.Attribute(name)?.Value is { } v && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    /// <summary>A direct child with this local name, as a number (a lap's totals, not its trackpoints').</summary>
    private static double? Own(XElement el, string name) =>
        el.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value is { } v
        && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    /// <summary>The first descendant with one of these local names (any namespace), as a number.</summary>
    private static double? Child(XElement el, params string[] names)
    {
        foreach (var d in el.Descendants())
            if (names.Contains(d.Name.LocalName) && !d.HasElements
                && double.TryParse(d.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                return v;
        return null;
    }
}
