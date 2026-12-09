using System.Globalization;
using System.Text.Json;

namespace AcwrApp.Core.Garmin;

/// <summary>A page of the activity list. <see cref="RawCount"/> counts every record Garmin returned, parsed or not.</summary>
public sealed record GarminActivityPage(IReadOnlyList<Workout> Items, int RawCount);

/// <summary>
/// Reads the JSON from <c>/activitylist-service/activities/search/activities</c>. Field names are the ones
/// Garmin Connect itself uses. Everything except the activity ID is optional, so a missing or renamed field
/// leaves a gap instead of breaking the sync.
/// </summary>
public static class GarminActivityParser
{
    public static GarminActivityPage Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = FindArray(doc.RootElement);
        if (list is null) return new GarminActivityPage(Array.Empty<Workout>(), 0);

        var items = new List<Workout>();
        int raw = 0;
        foreach (var e in list.Value.EnumerateArray())
        {
            raw++;
            if (ParseOne(e) is { } w) items.Add(w);
        }
        return new GarminActivityPage(items, raw);
    }

    public static Workout? ParseOne(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        if (!TryGetLong(e, "activityId", out var id) || id <= 0) return null;
        if (GetStart(e) is not { } start) return null;

        // Some fields live in a nested "summaryDTO" on the single-activity endpoint; accept either place.
        JsonElement? summary = e.TryGetProperty("summaryDTO", out var s) && s.ValueKind == JsonValueKind.Object ? s : null;
        double? Num(params string[] names)
        {
            foreach (var n in names)
            {
                if (GetDouble(e, n) is { } v) return v;
                if (summary is { } sum && GetDouble(sum, n) is { } v2) return v2;
            }
            return null;
        }

        return new Workout
        {
            Source = WorkoutSource.Garmin,
            GarminActivityId = id,
            StartLocal = start,
            Name = GetString(e, "activityName") ?? "",
            TypeKey = GetTypeKey(e),
            DurationSeconds = Num("duration", "movingDuration", "elapsedDuration") ?? 0,
            DistanceMeters = Positive(Num("distance")),
            AverageHr = Positive(Num("averageHR", "averageHr")),
            AveragePower = Positive(Num("avgPower", "averagePower")),
            NormalizedPower = Positive(Num("normPower", "normalizedPower")),
            IntensityFactor = Positive(Num("intensityFactor")),
            Tss = Positive(Num("trainingStressScore")),
            GarminTrainingLoad = Positive(Num("activityTrainingLoad")),
            GarminRpe = ToRpe(Num("directWorkoutRpe", "workoutRpe")),
            HasGps = Num("startLatitude") is { } lat && Math.Abs(lat) > 1e-6,
        };
    }

    /// <summary>
    /// Garmin stores the watch's perceived-effort answer as 10–100 in steps of 10 (some places use 1–10).
    /// </summary>
    public static int? ToRpe(double? raw)
    {
        if (raw is not { } v || v <= 0) return null;
        if (v > 10) v /= 10;
        return (int)Math.Clamp(Math.Round(v), 1, 10);
    }

    private static double? Positive(double? v) => v is > 0 ? v : null;

    /// <summary>The list is normally the whole response; tolerate it being wrapped in an object.</summary>
    private static JsonElement? FindArray(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array) return root;
        if (root.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in new[] { "activityList", "activities", "items", "results" })
            if (root.TryGetProperty(name, out var inner) && inner.ValueKind == JsonValueKind.Array)
                return inner;
        return null;
    }

    private static string GetTypeKey(JsonElement e)
    {
        foreach (var name in new[] { "activityType", "activityTypeDTO" })
            if (e.TryGetProperty(name, out var t) && t.ValueKind == JsonValueKind.Object && GetString(t, "typeKey") is { } k)
                return k;
        return "";
    }

    private static DateTime? GetStart(JsonElement e)
    {
        // Prefer the local wall-clock time; fall back to GMT converted to this computer's zone.
        if (GetString(e, "startTimeLocal") is { } local && TryParseTime(local, out var l)) return l;
        if (GetString(e, "startTimeGMT") is { } gmt && TryParseTime(gmt, out var g))
            return DateTime.SpecifyKind(g, DateTimeKind.Utc).ToLocalTime();
        return null;
    }

    private static bool TryParseTime(string s, out DateTime t)
    {
        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out t))
        {
            t = DateTime.SpecifyKind(t, DateTimeKind.Unspecified);
            return true;
        }
        return false;
    }

    private static string? GetString(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? GetDouble(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)) return d;
        if (v.ValueKind == JsonValueKind.String &&
            double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
        return null;
    }

    private static bool TryGetLong(JsonElement e, string name, out long value)
    {
        value = 0;
        if (!e.TryGetProperty(name, out var v)) return false;
        if (v.ValueKind == JsonValueKind.Number) return v.TryGetInt64(out value);
        return v.ValueKind == JsonValueKind.String &&
               long.TryParse(v.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }
}
