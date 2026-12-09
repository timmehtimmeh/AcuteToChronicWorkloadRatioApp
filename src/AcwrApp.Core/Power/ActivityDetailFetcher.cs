using AcwrApp.Core.Garmin;
using AcwrApp.Core.Import;

namespace AcwrApp.Core;

/// <summary>
/// Garmin's activity list only has summaries, so the app downloads each activity's .fit file once and keeps what it
/// needs from it: the power curve (and NP, if it was missing) for rides with power, and the GPS track for anything
/// recorded outdoors. The file itself isn't kept.
/// </summary>
public static class ActivityDetailFetcher
{
    /// <summary>How far back to fetch detailed power data (GPS tracks are fetched for any date).</summary>
    public const int MaxAgeDays = 365;

    private static bool Synced(Workout w) => !w.IsDeleted && !w.IsPlanned && w.GarminActivityId is not null;

    private static bool NeedsPower(Workout w, DateOnly today) =>
        !w.PowerDataFetched && w.PowerCurve is null && (w.AveragePower is not null || w.NormalizedPower is not null)
        && w.Date >= today.AddDays(-MaxAgeDays);

    private static bool NeedsTrack(Workout w) => w.HasGps && !w.HasTrack && !w.TrackFetched;

    /// <summary>Synced rides with power whose detailed power data hasn't been fetched yet, newest first.</summary>
    public static List<Workout> PowerCandidates(IEnumerable<Workout> workouts, DateOnly today) =>
        workouts.Where(w => Synced(w) && NeedsPower(w, today)).OrderByDescending(w => w.StartLocal).ToList();

    /// <summary>Synced activities recorded with GPS whose track hasn't been fetched yet, newest first.</summary>
    public static List<Workout> TrackCandidates(IEnumerable<Workout> workouts) =>
        workouts.Where(w => Synced(w) && NeedsTrack(w)).OrderByDescending(w => w.StartLocal).ToList();

    /// <summary>Everything that needs its file downloaded (power, track or both), newest first.</summary>
    public static List<Workout> Candidates(IEnumerable<Workout> workouts, DateOnly today) =>
        workouts.Where(w => Synced(w) && (NeedsPower(w, today) || NeedsTrack(w))).OrderByDescending(w => w.StartLocal).ToList();

    /// <summary>
    /// The power curve (and NP / average power) and GPS track from a downloaded .fit file, for the given ride. The
    /// track is left in <see cref="Workout.PendingTrack"/> for <see cref="TrackStore.SavePending"/>. Returns true if
    /// the file had power or GPS.
    /// </summary>
    public static bool ApplyFit(Workout ride, byte[] fit)
    {
        ride.PowerDataFetched = true;
        ride.TrackFetched = true;
        var sessions = FitImporter.Read(fit, $"{ride.GarminActivityId}_ACTIVITY.fit");

        var tracks = sessions.Where(s => s.PendingTrack is { Count: > 1 }).SelectMany(s => s.PendingTrack!).ToList();
        if (tracks.Count > 1)
        {
            ride.PendingTrack = tracks;
            ride.HasGps = true;
        }

        var curves = sessions.Where(s => s.PowerCurve != null).ToList();
        if (curves.Count == 0) return tracks.Count > 1;

        // Multisport files: keep the best of each duration across the sessions.
        var merged = new Dictionary<int, double>();
        foreach (var s in curves)
            foreach (var (d, p) in s.PowerCurve!)
                if (!merged.TryGetValue(d, out var cur) || p > cur) merged[d] = p;
        ride.PowerCurve = merged;
        ride.NormalizedPower ??= curves.Max(s => s.NormalizedPower);
        ride.AveragePower ??= curves.Max(s => s.AveragePower);
        return true;
    }

    /// <summary>Downloads and applies the file of each activity in turn. Returns how many had power or GPS.</summary>
    /// <param name="fetched">Called after each activity (on a worker thread), e.g. to save its track straight away.</param>
    public static async Task<int> FetchAsync(GarminConnectService garmin, IReadOnlyList<Workout> rides,
        IProgress<(int Done, int Total)>? progress, CancellationToken ct, Action<Workout>? fetched = null)
    {
        int got = 0;
        for (int i = 0; i < rides.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report((i, rides.Count));
            try
            {
                var fit = await garmin.DownloadFitAsync(rides[i].GarminActivityId!.Value, ct).ConfigureAwait(false);
                if (ApplyFit(rides[i], fit)) got++;
                fetched?.Invoke(rides[i]);
            }
            catch (InvalidDataException)
            {
                rides[i].PowerDataFetched = true; // unreadable file: don't keep retrying it
                rides[i].TrackFetched = true;
            }
            await Task.Delay(250, ct).ConfigureAwait(false); // be gentle with Garmin
        }
        progress?.Report((rides.Count, rides.Count));
        return got;
    }
}
