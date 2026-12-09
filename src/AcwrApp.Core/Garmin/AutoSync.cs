namespace AcwrApp.Core.Garmin;

/// <summary>When an automatic Garmin sync is due.</summary>
public static class AutoSync
{
    /// <summary>The choices offered: 0 is off.</summary>
    public static readonly int[] IntervalHours = { 0, 1, 6, 12, 24 };

    /// <summary>After a failed try (offline, Garmin down), wait this long before trying again, or the interval if shorter.</summary>
    public static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(15);

    /// <summary>
    /// True when it's time: syncing is on, the last successful sync (manual or automatic) was at least an interval
    /// ago, and any failed attempt was long enough ago to try again.
    /// </summary>
    public static bool IsDue(int intervalHours, DateTime? lastSyncUtc, DateTime? lastFailureUtc, DateTime nowUtc)
    {
        if (intervalHours <= 0) return false;
        var interval = TimeSpan.FromHours(intervalHours);
        if (lastSyncUtc is { } last && nowUtc - last < interval) return false;
        var retry = interval < RetryAfterFailure ? interval : RetryAfterFailure;
        return lastFailureUtc is not { } failed || nowUtc - failed >= retry;
    }

    /// <summary>When the next automatic sync should happen (null when it's off). In the past means "now".</summary>
    public static DateTime? NextUtc(int intervalHours, DateTime? lastSyncUtc, DateTime nowUtc) =>
        intervalHours <= 0 ? null : lastSyncUtc is { } last ? last.AddHours(intervalHours) : nowUtc;

    public static string Describe(int intervalHours) => intervalHours switch
    {
        <= 0 => "Off",
        1 => "Every hour",
        24 => "Once a day",
        _ => $"Every {intervalHours} hours",
    };
}
