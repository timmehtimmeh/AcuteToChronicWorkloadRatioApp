using AcwrApp.Core.Garmin;
using AcwrApp.Core.Import;

namespace AcwrApp.Core;

/// <summary>
/// Garmin's activity list only has summaries, so for rides with power the app downloads each ride's .fit file once
/// and keeps its power curve (and NP, if it was missing). Only the curve is kept, not the file.
/// </summary>
public static class PowerDataFetcher
{
    /// <summary>How far back to fetch detailed power data.</summary>
    public const int MaxAgeDays = 365;

    /// <summary>Synced rides with power whose detailed data hasn't been fetched yet, newest first.</summary>
    public static List<Workout> Candidates(IEnumerable<Workout> workouts, DateOnly today) =>
        workouts
            .Where(w => !w.IsDeleted && !w.IsPlanned && w.GarminActivityId is not null && !w.PowerDataFetched && w.PowerCurve is null)
            .Where(w => w.AveragePower is not null || w.NormalizedPower is not null)
            .Where(w => w.Date >= today.AddDays(-MaxAgeDays))
            .OrderByDescending(w => w.StartLocal)
            .ToList();

    /// <summary>
    /// The power curve (and NP / average power) from a downloaded .fit file, for the given ride. Returns false if
    /// the file had no power.
    /// </summary>
    public static bool ApplyFit(Workout ride, byte[] fit)
    {
        ride.PowerDataFetched = true;
        var sessions = FitImporter.Read(fit, $"{ride.GarminActivityId}_ACTIVITY.fit");
        var curves = sessions.Where(s => s.PowerCurve != null).ToList();
        if (curves.Count == 0) return false;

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

    /// <summary>Downloads and applies power data for each ride in turn. Returns how many got a power curve.</summary>
    public static async Task<int> FetchAsync(GarminConnectService garmin, IReadOnlyList<Workout> rides,
        IProgress<(int Done, int Total)>? progress, CancellationToken ct)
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
            }
            catch (InvalidDataException)
            {
                rides[i].PowerDataFetched = true; // unreadable file: don't keep retrying it
            }
            await Task.Delay(250, ct).ConfigureAwait(false); // be gentle with Garmin
        }
        progress?.Report((rides.Count, rides.Count));
        return got;
    }
}
