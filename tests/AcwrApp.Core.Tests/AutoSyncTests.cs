using AcwrApp.Core.Garmin;

namespace AcwrApp.Core.Tests;

public class AutoSyncTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 19, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void OnceADayByDefault()
    {
        Assert.Equal(24, new AppSettings().AutoSyncHours);
        // A settings file from before automatic sync existed gets the default too.
        var old = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{\"Ftp\": 250}")!;
        Assert.Equal(24, old.AutoSyncHours);
    }

    [Fact]
    public void OffIsNeverDue() => Assert.False(AutoSync.IsDue(0, null, null, Now));

    [Fact]
    public void NeverSyncedIsDueStraightAway() => Assert.True(AutoSync.IsDue(6, null, null, Now));

    [Theory]
    [InlineData(1, 59, false)]
    [InlineData(1, 60, true)]
    [InlineData(6, 300, false)]
    [InlineData(6, 360, true)]
    [InlineData(24, 1439, false)]
    [InlineData(24, 1440, true)]
    public void DueOnceTheIntervalHasPassed(int hours, int minutesAgo, bool due) =>
        Assert.Equal(due, AutoSync.IsDue(hours, Now.AddMinutes(-minutesAgo), null, Now));

    [Fact]
    public void AFailureWaitsBeforeTryingAgain()
    {
        var lastOk = Now.AddDays(-2);
        Assert.False(AutoSync.IsDue(24, lastOk, Now.AddMinutes(-5), Now));
        Assert.True(AutoSync.IsDue(24, lastOk, Now.AddMinutes(-15), Now));
    }

    [Fact]
    public void NextIsAnIntervalAfterTheLastSync()
    {
        Assert.Equal(Now.AddHours(12), AutoSync.NextUtc(12, Now, Now));
        Assert.Equal(Now, AutoSync.NextUtc(12, null, Now));
        Assert.Null(AutoSync.NextUtc(0, Now, Now));
        Assert.Equal(new[] { "Off", "Every hour", "Every 6 hours", "Every 12 hours", "Once a day" },
            AutoSync.IntervalHours.Select(AutoSync.Describe));
    }
}
