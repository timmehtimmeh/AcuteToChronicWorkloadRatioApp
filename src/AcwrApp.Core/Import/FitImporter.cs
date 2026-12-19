using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using AcwrApp.Core.Garmin;
using Dynastream.Fit;
using DateTime = System.DateTime;

namespace AcwrApp.Core.Import;

/// <summary>
/// Reads the session summary from a .fit activity file (or a ZIP of them, as Garmin's "Export Original" gives
/// you): start, duration, distance, heart rate, power, TSS and the watch's perceived effort. A multisport file
/// gives one workout per session.
/// </summary>
public static partial class FitImporter
{
    public const long MaxFitBytes = 64L * 1024 * 1024;

    public static IReadOnlyList<Workout> ReadFile(string path)
    {
        var bytes = System.IO.File.ReadAllBytes(path);
        var name = Path.GetFileName(path);
        if (LooksLikeZip(bytes)) return ReadZip(bytes);
        return Read(bytes, name);
    }

    public static IReadOnlyList<Workout> ReadZip(byte[] zipBytes)
    {
        var all = new List<Workout>();
        using var zip = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
        foreach (var entry in zip.Entries.Where(e => e.Name.EndsWith(".fit", StringComparison.OrdinalIgnoreCase)))
        {
            if (entry.Length > MaxFitBytes) continue;
            using var input = entry.Open();
            using var ms = new MemoryStream();
            input.CopyTo(ms);
            all.AddRange(Read(ms.ToArray(), entry.Name));
        }
        return all;
    }

    /// <summary>Parses one FIT file. <paramref name="fileName"/> is used to pick up Garmin's activity ID, if it has one.</summary>
    public static IReadOnlyList<Workout> Read(byte[] fitBytes, string fileName)
    {
        var decode = new Decode();
        var listener = new FitListener();
        decode.MesgEvent += listener.OnMesg;

        using (var ms = new MemoryStream(fitBytes))
        {
            if (!decode.IsFIT(ms)) throw new InvalidDataException($"{fileName} isn't a FIT file.");
            ms.Position = 0;
            try
            {
                decode.Read(ms);
            }
            catch (FitException ex)
            {
                // Keep whatever was decoded before the damage; a session message usually comes near the end, though.
                if (listener.FitMessages.SessionMesgs.Count == 0)
                    throw new InvalidDataException($"{fileName} couldn't be read: {ex.Message}", ex);
            }
        }

        var msgs = listener.FitMessages;
        var offset = LocalOffset(msgs);
        long? activityId = GarminIdFromFileName(fileName);
        var result = new List<Workout>();

        foreach (var s in msgs.SessionMesgs)
        {
            var startUtc = s.GetStartTime()?.GetDateTime();
            if (startUtc is null) continue;
            var startLocal = offset is { } o
                ? DateTime.SpecifyKind(startUtc.Value + o, DateTimeKind.Unspecified)
                : DateTime.SpecifyKind(DateTime.SpecifyKind(startUtc.Value, DateTimeKind.Utc).ToLocalTime(), DateTimeKind.Unspecified);

            var typeKey = TypeKey(s.GetSport()?.ToString(), s.GetSubSport()?.ToString());

            // The power records give the ride's power curve, and NP / average power when the head unit didn't
            // write them into the session.
            double? np = Positive(s.GetNormalizedPower());
            double? avgPower = Positive(s.GetAvgPower());
            var samples = PowerSamples(msgs, startUtc.Value, s.GetTotalElapsedTime() ?? s.GetTotalTimerTime() ?? 0);
            Dictionary<int, double>? curve = null;
            var track = TrackPoints(msgs, startUtc.Value, s.GetTotalElapsedTime() ?? s.GetTotalTimerTime() ?? 0);
            var hrHist = HeartRateTss.Histogram(HrSamples(msgs, startUtc.Value, s.GetTotalElapsedTime() ?? s.GetTotalTimerTime() ?? 0));
            if (samples.Count > 0 && samples.Any(x => x.Watts > 0))
            {
                np ??= TssEstimator.NormalizedPower(samples);
                avgPower ??= Positive(samples.Average(x => x.Watts));
                curve = PowerCurve.FromSamples(samples);
            }

            result.Add(new Workout
            {
                Source = WorkoutSource.FitFile,
                // Only a single-session file can be tied to Garmin's activity ID unambiguously.
                GarminActivityId = msgs.SessionMesgs.Count == 1 ? activityId : null,
                StartLocal = startLocal,
                Name = Path.GetFileNameWithoutExtension(fileName),
                TypeKey = typeKey,
                DurationSeconds = s.GetTotalTimerTime() ?? s.GetTotalElapsedTime() ?? 0,
                DistanceMeters = Positive(s.GetTotalDistance()),
                AverageHr = Positive(s.GetAvgHeartRate()),
                AveragePower = avgPower,
                NormalizedPower = np,
                IntensityFactor = Positive(s.GetIntensityFactor()),
                Tss = Positive(s.GetTrainingStressScore()),
                GarminRpe = GarminActivityParser.ToRpe(s.GetWorkoutRpe()),
                PowerCurve = curve,
                PowerDataFetched = true,
                PendingTrack = track,
                HasGps = track is { Count: > 1 },
                TrackFetched = true,
                HrHistogram = hrHist,
                HrDataFetched = true,
            });
        }
        return result;
    }

    /// <summary>The session's GPS track, cleaned of glitches and simplified; null without positions.</summary>
    private static List<GeoPoint>? TrackPoints(FitMessages msgs, DateTime startUtc, double elapsedSeconds)
    {
        var end = elapsedSeconds > 0 ? startUtc.AddSeconds(elapsedSeconds + 1) : DateTime.MaxValue;
        var raw = new List<(DateTime, GeoPoint)>();
        foreach (var r in msgs.RecordMesgs)
        {
            if (r.GetPositionLat() is not { } lat || r.GetPositionLong() is not { } lon) continue;
            if (r.GetTimestamp()?.GetDateTime() is not { } t || t < startUtc || t > end) continue;
            raw.Add((t, new GeoPoint(Track.FromSemicircles(lat), Track.FromSemicircles(lon))));
        }
        var clean = Track.Clean(raw);
        return clean.Count > 1 ? Track.Simplify(clean) : null;
    }

    /// <summary>Power from the record messages that fall inside a session.</summary>
    private static List<(DateTime Time, double Watts)> PowerSamples(FitMessages msgs, DateTime startUtc, double elapsedSeconds)
    {
        var end = elapsedSeconds > 0 ? startUtc.AddSeconds(elapsedSeconds + 1) : DateTime.MaxValue;
        var list = new List<(DateTime, double)>();
        foreach (var r in msgs.RecordMesgs)
        {
            if (r.GetPower() is not { } p || r.GetTimestamp()?.GetDateTime() is not { } t) continue;
            if (t < startUtc || t > end) continue;
            list.Add((t, p));
        }
        return list;
    }

    /// <summary>Heart rate from the record messages that fall inside a session.</summary>
    private static List<(DateTime Time, double Bpm)> HrSamples(FitMessages msgs, DateTime startUtc, double elapsedSeconds)
    {
        var end = elapsedSeconds > 0 ? startUtc.AddSeconds(elapsedSeconds + 1) : DateTime.MaxValue;
        var list = new List<(DateTime, double)>();
        foreach (var r in msgs.RecordMesgs)
        {
            if (r.GetHeartRate() is not { } hr || hr == 0 || r.GetTimestamp()?.GetDateTime() is not { } t) continue;
            if (t < startUtc || t > end) continue;
            list.Add((t, hr));
        }
        return list;
    }

    /// <summary>The difference between local and UTC time, from the activity message's local timestamp.</summary>
    private static TimeSpan? LocalOffset(FitMessages msgs)
    {
        var a = msgs.ActivityMesgs.FirstOrDefault();
        if (a?.GetLocalTimestamp() is not { } local || a.GetTimestamp() is not { } utc) return null;
        var offset = TimeSpan.FromSeconds((long)local - (long)utc.GetTimeStamp());
        return offset.Duration() <= TimeSpan.FromHours(15) ? offset : null;
    }

    /// <summary>Garmin names exported files "&lt;activityId&gt;_ACTIVITY.fit" (or just the ID).</summary>
    public static long? GarminIdFromFileName(string fileName)
    {
        var m = GarminFileName().Match(Path.GetFileNameWithoutExtension(fileName));
        return m.Success && long.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            ? id : null;
    }

    [GeneratedRegex(@"^(\d{8,13})(?:_ACTIVITY)?$", RegexOptions.IgnoreCase)]
    private static partial Regex GarminFileName();

    /// <summary>Maps FIT sport and sub-sport names onto Garmin Connect's type keys, so both sources look the same.</summary>
    public static string TypeKey(string? sport, string? subSport)
    {
        string sp = sport ?? "", sub = subSport ?? "";
        if (sp == "Cycling")
        {
            return sub switch
            {
                "Track" => "track_cycling",
                "Road" => "road_biking",
                "Mountain" or "Downhill" => "mountain_biking",
                "Gravel" or "GravelCycling" => "gravel_cycling",
                "Cyclocross" => "cyclocross",
                "IndoorCycling" or "Spin" => "indoor_cycling",
                "VirtualActivity" => "virtual_ride",
                _ => "cycling",
            };
        }
        if (sp == "Running")
        {
            return sub switch
            {
                "Treadmill" => "treadmill_running",
                "Trail" => "trail_running",
                "Track" => "track_running",
                "VirtualActivity" => "virtual_run",
                _ => "running",
            };
        }
        if (sp == "Training" && sub == "StrengthTraining") return "strength_training";
        if (sp == "Training" && sub == "Yoga") return "yoga";
        if (sp.Length == 0) return "";
        return SnakeCase(sp);
    }

    private static string SnakeCase(string pascal)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < pascal.Length; i++)
        {
            if (i > 0 && char.IsUpper(pascal[i])) sb.Append('_');
            sb.Append(char.ToLowerInvariant(pascal[i]));
        }
        return sb.ToString();
    }

    private static double? Positive(float? v) => v is > 0 ? v : null;
    private static double? Positive(double? v) => v is > 0 ? v : null;
    private static double? Positive(ushort? v) => v is > 0 ? v : null;
    private static double? Positive(byte? v) => v is > 0 ? v : null;

    private static bool LooksLikeZip(byte[] d) => d.Length >= 4 && d[0] == (byte)'P' && d[1] == (byte)'K';
}
