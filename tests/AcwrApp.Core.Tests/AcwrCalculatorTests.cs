using AcwrApp.Core;

namespace AcwrApp.Core.Tests;

public class AcwrCalculatorTests
{
    private static readonly DateOnly Day0 = new(2026, 9, 1);

    /// <summary>One 60-minute workout per day with the given TSS (and RPE 5, so session RPE = 300).</summary>
    private static List<Workout> Daily(params double[] tss) =>
        tss.Select((t, i) => new Workout
        {
            StartLocal = Day0.AddDays(i).ToDateTime(new TimeOnly(18, 0)),
            DurationSeconds = 3600,
            Tss = t > 0 ? t : null,
            Rpe = t > 0 ? 5 : null,
        }).Where(w => w.Tss != null).ToList();

    [Fact]
    public void ConstantLoadGivesRatioOfOne_Rolling()
    {
        var w = Daily(Enumerable.Repeat(100.0, 40).ToArray());
        var s = AcwrCalculator.Compute(w, LoadMetric.Tss, new AcwrOptions(Method: AcwrMethod.RollingAverage), Day0.AddDays(39));

        Assert.Equal(40, s.Count);
        Assert.False(s[26].HasEnoughHistory);
        Assert.True(s[27].HasEnoughHistory);
        Assert.Equal(1.0, s[39].Ratio!.Value, 6);
        Assert.Equal(100.0, s[39].Acute, 6);
        Assert.Equal(100.0, s[39].Chronic, 6);
    }

    [Fact]
    public void ConstantLoadGivesRatioOfOne_Ewma()
    {
        var w = Daily(Enumerable.Repeat(80.0, 60).ToArray());
        var s = AcwrCalculator.Compute(w, LoadMetric.Tss, new AcwrOptions(), Day0.AddDays(59));
        // Seeded at the mean of the first 28 days, so a steady load is 1.0 from the very first day.
        Assert.All(s, d => Assert.Equal(1.0, d.Ratio!.Value, 6));
    }

    [Fact]
    public void RollingAveragesMatchHandCalculation()
    {
        // 27 days of 50, then a 400 spike on day 28 (index 27).
        var loads = Enumerable.Repeat(50.0, 27).Append(400.0).ToArray();
        var s = AcwrCalculator.Compute(Daily(loads), LoadMetric.Tss, new AcwrOptions(Method: AcwrMethod.RollingAverage), Day0.AddDays(27));

        double acute = (6 * 50 + 400) / 7.0;
        double chronic = (27 * 50 + 400) / 28.0;
        Assert.Equal(acute, s[27].Acute, 6);
        Assert.Equal(chronic, s[27].Chronic, 6);
        Assert.Equal(acute / chronic, s[27].Ratio!.Value, 6);
    }

    [Fact]
    public void UncoupledLeavesAcuteWeekOutOfChronic()
    {
        var loads = Enumerable.Repeat(50.0, 21).Concat(Enumerable.Repeat(100.0, 7)).ToArray();
        var opt = new AcwrOptions(Method: AcwrMethod.RollingAverage, Uncoupled: true);
        var s = AcwrCalculator.Compute(Daily(loads), LoadMetric.Tss, opt, Day0.AddDays(27));

        Assert.Equal(100.0, s[27].Acute, 6);
        Assert.Equal(50.0, s[27].Chronic, 6); // days 1–21 only
        Assert.Equal(2.0, s[27].Ratio!.Value, 6);
    }

    [Fact]
    public void EwmaMatchesRecurrence()
    {
        var loads = Enumerable.Repeat(60.0, 30).Append(300.0).ToArray();
        var s = AcwrCalculator.Compute(Daily(loads), LoadMetric.Tss, new AcwrOptions(), Day0.AddDays(30));

        double la = 2.0 / 8, lc = 2.0 / 29;
        double acute = 300 * la + (1 - la) * 60;
        double chronic = 300 * lc + (1 - lc) * 60;
        Assert.Equal(acute, s[30].Acute, 6);
        Assert.Equal(chronic, s[30].Chronic, 6);
    }

    [Fact]
    public void RestDaysCountAsZero()
    {
        var w = Daily(100, 0, 0, 0, 0, 0, 0, 100);
        var s = AcwrCalculator.Compute(w, LoadMetric.Tss, new AcwrOptions(Method: AcwrMethod.RollingAverage), Day0.AddDays(7));
        Assert.Equal(8, s.Count);
        Assert.Equal(0, s[3].Load);
        Assert.Equal(100.0 / 7, s[6].Acute, 6);
    }

    [Fact]
    public void SessionRpeIsEffortTimesMinutes()
    {
        var w = new Workout { StartLocal = Day0.ToDateTime(TimeOnly.MinValue), DurationSeconds = 75 * 60, Rpe = 7 };
        Assert.Equal(525, w.SessionRpeLoad);
        Assert.Equal(525, w.Load(LoadMetric.SessionRpe));
    }

    [Fact]
    public void YourRpeAndTssWinOverImportedValues()
    {
        var w = new Workout { DurationSeconds = 3600, GarminRpe = 4, Tss = 90 };
        Assert.Equal(4, w.EffectiveRpe);
        Assert.True(w.RpeFromWatch);
        w.Rpe = 6;
        w.TssOverride = 120;
        Assert.Equal(6, w.EffectiveRpe);
        Assert.False(w.RpeFromWatch);
        Assert.Equal(120, w.EffectiveTss);
    }

    [Fact]
    public void WorkoutsWithoutTheMetricAreCountedAsMissing()
    {
        var w = new List<Workout>
        {
            new() { StartLocal = Day0.ToDateTime(new TimeOnly(9, 0)), DurationSeconds = 3600, Tss = 50 },
            new() { StartLocal = Day0.ToDateTime(new TimeOnly(18, 0)), DurationSeconds = 3600, Rpe = 6 },
        };
        var tss = AcwrCalculator.Compute(w, LoadMetric.Tss, new AcwrOptions(), Day0);
        var rpe = AcwrCalculator.Compute(w, LoadMetric.SessionRpe, new AcwrOptions(), Day0);
        Assert.Equal(1, tss[0].WorkoutsMissingLoad);
        Assert.Equal(50, tss[0].Load);
        Assert.Equal(1, rpe[0].WorkoutsMissingLoad);
        Assert.Equal(360, rpe[0].Load);
        Assert.Equal(1, AcwrCalculator.MissingInWindow(w, LoadMetric.Tss, Day0, 28));
    }

    [Fact]
    public void MissingWorkoutsListsThoseInTheWindowOldestFirst()
    {
        Workout At(int daysAgo, double? tss, bool planned = false) => new()
        {
            Source = planned ? WorkoutSource.Planned : WorkoutSource.Garmin,
            StartLocal = Day0.AddDays(-daysAgo).ToDateTime(new TimeOnly(9, 0)), DurationSeconds = 3600, Tss = tss,
        };
        var inWindowNew = At(2, null);
        var inWindowOld = At(20, null);
        var w = new List<Workout> { inWindowNew, At(3, 60), inWindowOld, At(28, null), At(1, null, planned: true) };
        var missing = AcwrCalculator.MissingWorkouts(w, LoadMetric.Tss, Day0, 28);
        Assert.Equal(new[] { inWindowOld, inWindowNew }, missing); // 28 days ago is outside a 28-day window
        Assert.Equal(2, AcwrCalculator.MissingInWindow(w, LoadMetric.Tss, Day0, 28));
    }

    [Fact]
    public void DeletedWorkoutsAreIgnored()
    {
        var w = Daily(100, 100);
        w[1].IsDeleted = true;
        var s = AcwrCalculator.Compute(w, LoadMetric.Tss, new AcwrOptions(), Day0.AddDays(1));
        Assert.Equal(0, s[1].Load);
    }

    [Fact]
    public void NoWorkoutsGivesEmptySeries()
    {
        Assert.Empty(AcwrCalculator.Compute(Array.Empty<Workout>(), LoadMetric.Tss, new AcwrOptions(), Day0));
    }

    [Theory]
    [InlineData(0.5, AcwrZone.Low)]
    [InlineData(0.79, AcwrZone.Low)]
    [InlineData(0.8, AcwrZone.Optimal)]
    [InlineData(1.3, AcwrZone.Optimal)]
    [InlineData(1.31, AcwrZone.High)]
    [InlineData(1.5, AcwrZone.High)]
    [InlineData(1.51, AcwrZone.VeryHigh)]
    public void ZoneBoundaries(double ratio, AcwrZone zone) => Assert.Equal(zone, AcwrCalculator.Classify(ratio));

    [Fact]
    public void OptionsAreClampedToSaneValues()
    {
        var o = new AcwrOptions(AcuteDays: 10, ChronicDays: 5).Validated();
        Assert.True(o.ChronicDays > o.AcuteDays);
    }
}
