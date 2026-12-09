namespace AcwrApp.Core.Garmin;

public sealed record GarminSyncResult(int Fetched, MergeResult Merge, DateTime? NewestStart);

/// <summary>Pulls activities from Garmin Connect back to a date and merges them into the store.</summary>
public static class GarminSync
{
    public const int PageSize = 50;

    /// <summary>A hard stop so a bad response can't page forever (50 × 60 = 3000 activities).</summary>
    public const int MaxPages = 60;

    /// <summary>
    /// Fetches activities newest first until one starts before <paramref name="since"/>. Doesn't touch the store,
    /// so the caller can merge on its own (UI) thread.
    /// </summary>
    /// <param name="fetchPage">Normally <see cref="GarminConnectService.GetActivitiesAsync"/>; swappable for tests.</param>
    public static async Task<List<Workout>> FetchSinceAsync(
        Func<int, int, CancellationToken, Task<GarminActivityPage>> fetchPage,
        DateTime since,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var fetched = new List<Workout>();
        for (int page = 0; page < MaxPages; page++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(fetched.Count == 0
                ? "Asking Garmin for your activities…"
                : $"Fetched {fetched.Count} activities so far…");

            var result = await fetchPage(page * PageSize, PageSize, ct).ConfigureAwait(false);
            fetched.AddRange(result.Items.Where(w => w.StartLocal >= since));

            bool reachedSince = result.Items.Count > 0 && result.Items.Min(w => w.StartLocal) < since;
            if (result.RawCount < PageSize || reachedSince) break;
        }
        return fetched;
    }

    /// <summary>Fetches and merges in one go (handy for tests and scripts).</summary>
    public static async Task<GarminSyncResult> SyncAsync(
        Func<int, int, CancellationToken, Task<GarminActivityPage>> fetchPage,
        WorkoutStore store,
        DateTime since,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var fetched = await FetchSinceAsync(fetchPage, since, progress, ct).ConfigureAwait(false);
        var merge = store.Merge(fetched);
        return new GarminSyncResult(fetched.Count, merge, Newest(fetched));
    }

    public static DateTime? Newest(IReadOnlyCollection<Workout> fetched) =>
        fetched.Count > 0 ? fetched.Max(w => w.StartLocal) : null;

    /// <summary>
    /// Where the next sync should start: a week before the newest activity seen last time (so late edits on Garmin,
    /// like a TSS that appears after you set your FTP, still come through), or <paramref name="firstSyncDays"/> back.
    /// </summary>
    public static DateTime SyncStart(AppSettings settings, DateTime now)
    {
        if (settings.LastSyncedActivityStart is { } last) return last.Date.AddDays(-7);
        return now.Date.AddDays(-Math.Max(settings.FirstSyncDays, settings.ChronicDays + 7));
    }
}
