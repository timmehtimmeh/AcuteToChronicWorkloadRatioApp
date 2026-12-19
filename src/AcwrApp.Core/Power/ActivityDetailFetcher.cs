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

    /// <summary>
    /// For TSS from time in heart-rate zones: a workout with heart rate but no power or TSS, not read for it yet, from
    /// <paramref name="since"/> on (the start of the Import from Garmin period; null = any date).
    /// </summary>
    private static bool NeedsHr(Workout w, DateOnly? since) =>
        !w.HrDataFetched && w.HrHistogram is null && w.AverageHr is > 0 && w.NormalizedPower is null && w.AveragePower is null
        && w.Tss is null && (since is null || w.Date >= since.Value);

    /// <summary>Workouts whose file is wanted for heart rate (only when TSS from heart-rate zones is chosen), from
    /// <paramref name="since"/> on (null = any date), newest first.</summary>
    public static List<Workout> HrCandidates(IEnumerable<Workout> workouts, DateOnly? since) =>
        workouts.Where(w => Synced(w) && NeedsHr(w, since)).OrderByDescending(w => w.StartLocal).ToList();

    /// <summary>Synced rides with power whose detailed power data hasn't been fetched yet, newest first.</summary>
    public static List<Workout> PowerCandidates(IEnumerable<Workout> workouts, DateOnly today) =>
        workouts.Where(w => Synced(w) && NeedsPower(w, today)).OrderByDescending(w => w.StartLocal).ToList();

    /// <summary>Synced activities recorded with GPS whose track hasn't been fetched yet, newest first.</summary>
    public static List<Workout> TrackCandidates(IEnumerable<Workout> workouts) =>
        workouts.Where(w => Synced(w) && NeedsTrack(w)).OrderByDescending(w => w.StartLocal).ToList();

    /// <summary>Everything that needs its file downloaded (power, track, or with <paramref name="wantHr"/> heart rate
    /// from <paramref name="hrSince"/> on), newest first.</summary>
    public static List<Workout> Candidates(IEnumerable<Workout> workouts, DateOnly today, bool wantHr = false, DateOnly? hrSince = null) =>
        workouts.Where(w => Synced(w) && (NeedsPower(w, today) || NeedsTrack(w) || wantHr && NeedsHr(w, hrSince)))
            .OrderByDescending(w => w.StartLocal).ToList();

    /// <summary>
    /// The power curve (and NP / average power) and GPS track from a downloaded .fit file, for the given ride. The
    /// track is left in <see cref="Workout.PendingTrack"/> for <see cref="TrackStore.SavePending"/>. Returns true if
    /// the file had power, GPS or heart rate.
    /// </summary>
    public static bool ApplyFit(Workout ride, byte[] fit)
    {
        ride.PowerDataFetched = true;
        ride.TrackFetched = true;
        ride.HrDataFetched = true;
        var sessions = FitImporter.Read(fit, $"{ride.GarminActivityId}_ACTIVITY.fit");
        ride.HrHistogram ??= HeartRateTss.Merge(sessions.Select(s => s.HrHistogram));

        var tracks = sessions.Where(s => s.PendingTrack is { Count: > 1 }).SelectMany(s => s.PendingTrack!).ToList();
        if (tracks.Count > 1)
        {
            ride.PendingTrack = tracks;
            ride.HasGps = true;
        }

        var curves = sessions.Where(s => s.PowerCurve != null).ToList();
        if (curves.Count == 0) return tracks.Count > 1 || ride.HrHistogram != null;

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

    /// <summary>How many server errors in a row stop a download (Garmin is probably having trouble).</summary>
    public const int MaxErrorsInARow = 5;

    /// <summary>
    /// Whether an error is about this one activity, so the download skips it and carries on: Garmin has no file for
    /// it (404/410, e.g. an activity entered by hand) or sent one without a .fit inside.
    /// </summary>
    public static bool OnlyThisActivity(GarminException ex) =>
        ex.NoFile || ex.Status is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Gone
            or System.Net.HttpStatusCode.NoContent or System.Net.HttpStatusCode.BadRequest;

    /// <summary>
    /// Downloads and applies the file of each activity in turn. Activities Garmin has no file for are skipped (and
    /// not asked for again); a server error skips the activity for now, and <see cref="MaxErrorsInARow"/> of them in a
    /// row stop the download, as do errors that affect every request (key, connection, rate limit).
    /// </summary>
    /// <param name="fetched">Called after each activity (on a worker thread), e.g. to save its track straight away.</param>
    public static async Task<DetailFetchResult> FetchAsync(GarminConnectService garmin, IReadOnlyList<Workout> rides,
        IProgress<(int Done, int Total)>? progress, CancellationToken ct, Action<Workout>? fetched = null)
    {
        int got = 0, noFile = 0, failed = 0, errorsInARow = 0;
        for (int i = 0; i < rides.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report((i, rides.Count));
            try
            {
                var fit = await garmin.DownloadFitAsync(rides[i].GarminActivityId!.Value, ct).ConfigureAwait(false);
                if (ApplyFit(rides[i], fit)) got++;
                fetched?.Invoke(rides[i]);
                errorsInARow = 0;
            }
            catch (InvalidDataException)
            {
                rides[i].PowerDataFetched = true; // unreadable file: don't keep retrying it
                rides[i].TrackFetched = true;
                rides[i].HrDataFetched = true;
                errorsInARow = 0;
            }
            catch (GarminException ex) when (OnlyThisActivity(ex))
            {
                rides[i].PowerDataFetched = true; // nothing to download for this one: don't ask again
                rides[i].TrackFetched = true;
                rides[i].HrDataFetched = true;
                noFile++;
                errorsInARow = 0;
            }
            catch (GarminException ex) when (ex.Status is { } st && (int)st >= 500 && ++errorsInARow < MaxErrorsInARow)
            {
                failed++; // left as it is, so a later download tries it again
            }
            await Task.Delay(250, ct).ConfigureAwait(false); // be gentle with Garmin
        }
        progress?.Report((rides.Count, rides.Count));
        return new DetailFetchResult(got, noFile, failed);
    }
}

/// <summary>
/// How a download of activity files went: how many had power or GPS, how many Garmin had no file for, and how many
/// failed for now (tried again next time).
/// </summary>
public sealed record DetailFetchResult(int Got, int NoFile, int Failed);
