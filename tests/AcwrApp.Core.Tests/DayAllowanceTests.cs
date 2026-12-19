using AcwrApp.Core;

namespace AcwrApp.Core.Tests;

public sealed class DayAllowanceTests
{
    private static readonly DateOnly Today = new(2026, 12, 8);

    private static List<Workout> History(Func<int, int> rpe, Func<int, double>? tss = null) =>
        Enumerable.Range(1, 42).Select(i => new Workout
        {
            Source = WorkoutSource.Garmin,
            StartLocal = Today.AddDays(-i).ToDateTime(new TimeOnly(8, 0)),
            DurationSeconds = 3600,
            Tss = tss?.Invoke(i) ?? 100,
            Rpe = rpe(i),
        }).ToList();

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // a week that felt harder than its TSS: the session-RPE ratio is the tighter one
    public void TheLimitsAreWhatTheCheckAgreesWith(bool hardWeek)
    {
        var all = History(i => hardWeek && i <= 7 ? 7 : 5);
        var opt = new AcwrOptions();
        var day = Today.AddDays(1);
        var a = RideCheck.Allowance(all, Today, day, opt);
        Assert.True(a.HasAny);
        Assert.False(a.RestOnly);

        // The most TSS is a go (counting the session-RPE load it usually brings); a bit more isn't.
        double tMax = Math.Floor(a.TssMax!.Value);
        Assert.NotEqual(CheckVerdict.NoGo, RideCheck.Check(all, Today, day, tMax, null, null, opt).Verdict);
        Assert.Equal(CheckVerdict.NoGo, RideCheck.Check(all, Today, day, tMax + 3, null, null, opt).Verdict);
        // The same in minutes at an RPE.
        double minutes = Math.Floor(a.SrpeMax!.Value / 6);
        Assert.NotEqual(CheckVerdict.NoGo, RideCheck.Check(all, Today, day, null, 6, minutes, opt).Verdict);
        Assert.Equal(CheckVerdict.NoGo, RideCheck.Check(all, Today, day, null, 6, minutes + 3, opt).Verdict);
        // It matches the limit a no-go gives in the same terms.
        Assert.Equal(RideCheck.Check(all, Today, day, 1000, null, null, opt).LimitTss!.Value, a.TssMax!.Value, 6);
    }

    [Fact]
    public void TheLeastIsWhatGetsOutOfTheEasyZone()
    {
        // Light week after a heavy month: resting would leave the ratios low.
        var all = History(i => 5, i => i <= 7 ? 40 : 120);
        var opt = new AcwrOptions();
        var day = Today.AddDays(1);
        var a = RideCheck.Allowance(all, Today, day, opt);
        Assert.False(a.RestIsGreen);
        Assert.True(a.TssMin > 0);
        Assert.Equal(CheckVerdict.GoEasy, RideCheck.Check(all, Today, day, Math.Floor(a.TssMin!.Value) - 3, null, null, opt).Verdict);
        if (!a.GreenOutOfReach)
            Assert.Equal(CheckVerdict.Go, RideCheck.Check(all, Today, day, Math.Ceiling(a.TssMin.Value) + 1, null, null, opt).Verdict);
    }

    [Fact]
    public void AfterABigBlockOnlyRestFits()
    {
        var all = History(i => i <= 4 ? 9 : 4, i => i <= 4 ? 300 : 60);
        var a = RideCheck.Allowance(all, Today, Today, new AcwrOptions());
        Assert.True(a.RestOnly);
    }

    [Fact]
    public void NothingToSayWithoutHistory()
    {
        var a = RideCheck.Allowance(new List<Workout>(), Today, Today, new AcwrOptions());
        Assert.False(a.HasAny);
    }

    [Fact]
    public void ARideAlreadyDoneThatDayCounts()
    {
        var all = History(i => 5);
        var before = RideCheck.Allowance(all, Today, Today, new AcwrOptions());
        all.Add(new Workout { Source = WorkoutSource.Garmin, StartLocal = Today.ToDateTime(new TimeOnly(7, 0)), DurationSeconds = 3600, Tss = 50, Rpe = 4 });
        var after = RideCheck.Allowance(all, Today, Today, new AcwrOptions());
        Assert.True(after.TssMax < before.TssMax - 40);
    }

    [Fact]
    public void ThePlannerCanAimForTheTopOfTheGreenZone()
    {
        var plan = RidePlanner.Suggest(History(i => 5), Today, new PlanRequest(Today.AddDays(1), 7, TargetRatio: 1.3), new AcwrOptions());
        Assert.All(plan.Days, d =>
        {
            Assert.InRange(d.TssRatio!.Value, 0.8, 1.3);
            Assert.InRange(d.RpeRatio!.Value, 0.8, 1.3);
        });
        var steady = RidePlanner.Suggest(History(i => 5), Today, new PlanRequest(Today.AddDays(1), 7, TargetRatio: 1.0), new AcwrOptions());
        Assert.True(plan.Days.Average(d => d.TssRatio!.Value) > steady.Days.Average(d => d.TssRatio!.Value));
    }
}
