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
        CancellationToken ct,
        IProgress<double?>? fraction = null)
    {
        var fetched = new List<Workout>();
        var now = DateTime.Now;
        // Going back years (a first sync of everything) needs more pages than a routine sync.
        int maxPages = since < DateTime.Now.AddYears(-2) ? MaxPagesForRange : MaxPages;
        for (int page = 0; page < maxPages; page++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(fetched.Count == 0
                ? "Asking Garmin for your activities…"
                : $"Fetched {fetched.Count} activities so far…");

            var result = await fetchPage(page * PageSize, PageSize, ct).ConfigureAwait(false);
            fetched.AddRange(result.Items.Where(w => w.StartLocal >= since));
            fraction?.Report(Covered(result, since, now));

            bool reachedSince = result.Items.Count > 0 && result.Items.Min(w => w.StartLocal) < since;
            if (result.RawCount < PageSize || reachedSince) break;
        }
        return fetched;
    }

    /// <summary>
    /// How far paging (newest first) has got back from <paramref name="now"/> towards <paramref name="back"/>, as 0–1;
    /// null when there's no start date to measure against (everything on Garmin).
    /// </summary>
    public static double? Covered(GarminActivityPage page, DateTime back, DateTime now)
    {
        if (back <= DateTime.MinValue.AddYears(1) || back >= now) return null;
        if (page.Items.Count == 0) return 1;
        var oldest = page.Items.Min(w => w.StartLocal);
        return Math.Clamp((now - oldest).TotalSeconds / (now - back).TotalSeconds, 0, 1);
    }

    /// <summary>A longer stop for fetching an older period, which can mean paging past years of newer activities.</summary>
    public const int MaxPagesForRange = 400;

    /// <summary>
    /// Fetches the activities that started between <paramref name="from"/> and <paramref name="to"/> (inclusive),
    /// paging newest first past anything newer and stopping once past <paramref name="from"/>.
    /// </summary>
    public static async Task<List<Workout>> FetchBetweenAsync(
        Func<int, int, CancellationToken, Task<GarminActivityPage>> fetchPage,
        DateTime from, DateTime to,
        IProgress<string>? progress,
        CancellationToken ct,
        IProgress<double?>? fraction = null)
    {
        var fetched = new List<Workout>();
        var now = DateTime.Now;
        int seen = 0;
        for (int page = 0; page < MaxPagesForRange; page++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(fetched.Count > 0 ? $"Found {fetched.Count} activities from that period so far…"
                : seen > 0 ? $"Looking back through your activities ({seen:#,0} checked)…"
                : "Asking Garmin for your activities…");
            var result = await fetchPage(page * PageSize, PageSize, ct).ConfigureAwait(false);
            seen += result.Items.Count;
            fetched.AddRange(result.Items.Where(w => w.StartLocal >= from && w.StartLocal <= to));
            fraction?.Report(Covered(result, from, now));
            bool pastStart = result.Items.Count > 0 && result.Items.Min(w => w.StartLocal) < from;
            if (result.RawCount < PageSize || pastStart) break;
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
        // First sync: the period chosen in Settings, from its start up to now (a date range's end doesn't stop a sync).
        return settings.GarminSpan(now).From;
    }
}
