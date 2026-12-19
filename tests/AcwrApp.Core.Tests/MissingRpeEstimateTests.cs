using AcwrApp.Core;

namespace AcwrApp.Core.Tests;

public sealed class MissingRpeEstimateTests
{
    private static readonly DateOnly Today = new(2026, 12, 19);

    private static Workout Ride(int daysAgo, double tss, int? rpe, int minutes = 60) => new()
    {
        Source = WorkoutSource.Garmin,
        StartLocal = Today.AddDays(-daysAgo).ToDateTime(new TimeOnly(8, 0)),
        DurationSeconds = minutes * 60,
        Tss = tss,
        Rpe = rpe,
    };

    /// <summary>Two months of daily 50 TSS hours; only the last week has RPE (5, so 300 session RPE = 6 per TSS).</summary>
    private static List<Workout> GappyHistory() =>
        Enumerable.Range(1, 60).Select(i => Ride(i, 50, i <= 7 ? 5 : null)).ToList();

    [Fact]
    public void EstimatesFromYourRatedWorkoutsOnly()
    {
        var all = GappyHistory();
        Assert.Equal(6, MissingRpeEstimate.RpePerTss(all));
        Assert.Equal(53, MissingRpeEstimate.Apply(all, on: true));
        var old = all.First(w => w.Rpe is null);
        Assert.True(old.SessionRpeIsEstimated);
        Assert.Equal(300, old.SessionRpeLoad);
        Assert.Null(old.EffectiveRpe); // still asks for an RPE
        Assert.Equal(6, MissingRpeEstimate.RpePerTss(all)); // estimates don't feed back into it

        // Your RPE replaces it; turning it off clears it.
        old.Rpe = 3;
        MissingRpeEstimate.Apply(all, on: true);
        Assert.False(old.SessionRpeIsEstimated);
        Assert.Equal(180, old.SessionRpeLoad);
        MissingRpeEstimate.Apply(all, on: false);
        Assert.All(all.Where(w => w.Rpe is null), w => Assert.Null(w.SessionRpeLoad));
    }

    [Fact]
    public void NeedsAFewRatedWorkoutsAndATss()
    {
        var all = new List<Workout> { Ride(1, 50, 5), Ride(2, 50, 5), Ride(3, 50, null) };
        Assert.Null(MissingRpeEstimate.RpePerTss(all));
        Assert.Equal(0, MissingRpeEstimate.Apply(all, on: true));
        all.Add(Ride(4, 50, 5));
        var noTss = Ride(5, 0, null); noTss.Tss = null;
        all.Add(noTss);
        Assert.Equal(1, MissingRpeEstimate.Apply(all, on: true));
        Assert.Null(noTss.SessionRpeLoad);
    }

    [Fact]
    public void TheShortWorkoutRuleComesFirst()
    {
        var all = GappyHistory();
        var warmUp = Ride(0, 5, null, minutes: 6);
        all.Add(warmUp);
        ShortWorkoutRpe.Apply(all, 10);
        MissingRpeEstimate.Apply(all, on: true);
        Assert.False(warmUp.SessionRpeIsEstimated);
        Assert.Equal(6, warmUp.SessionRpeLoad); // RPE 1 × 6 min
    }

    [Fact]
    public void FillingTheGapsBringsTheSessionRpeRatioBackAndThePlanUp()
    {
        var all = GappyHistory();
        var opt = new AcwrOptions();
        double before = AcwrCalculator.Compute(all, LoadMetric.SessionRpe, opt, Today.AddDays(-1))[^1].Ratio!.Value;
        var heldPlan = RidePlanner.Suggest(all, Today, new PlanRequest(Today, 14, 1.3), opt);
        Assert.True(before > 1.3);
        var note = Assert.Single(heldPlan.Notes, n => n.Contains("holding this plan back"));
        Assert.Contains("session-RPE ratio", note);
        Assert.Contains("have no RPE", note);
        Assert.Contains("Estimate missing RPE from TSS", note);

        MissingRpeEstimate.Apply(all, on: true);
        double after = AcwrCalculator.Compute(all, LoadMetric.SessionRpe, opt, Today.AddDays(-1))[^1].Ratio!.Value;
        Assert.InRange(after, 0.9, 1.1);
        var plan = RidePlanner.Suggest(all, Today, new PlanRequest(Today, 14, 1.3), opt);
        Assert.True(plan.Days.Average(d => d.TssRatio!.Value) > heldPlan.Days.Average(d => d.TssRatio!.Value) + 0.15);
        Assert.DoesNotContain(plan.Notes, n => n.Contains("no RPE"));
    }

    [Fact]
    public void NoNoteWhenThePlanReachesTheTarget()
    {
        var all = Enumerable.Range(1, 60).Select(i => Ride(i, 50, 5, minutes: 60)).ToList();
        var plan = RidePlanner.Suggest(all, Today, new PlanRequest(Today, 7, 1.1), new AcwrOptions());
        Assert.DoesNotContain(plan.Notes, n => n.Contains("holding this plan back"));
        Assert.DoesNotContain(plan.Notes, n => n.Contains("rides already planned"));
    }

    [Fact]
    public void UndoPutsTheSettingBack()
    {
        var store = new WorkoutStore(Path.Combine(Path.GetTempPath(), "acwr-est-" + Guid.NewGuid().ToString("N") + ".json"));
        var settings = new AppSettings { EstimateMissingRpe = true };
        var snap = UndoSnapshot.Capture(store, settings);
        settings.EstimateMissingRpe = false;
        UndoSnapshot.Restore(snap, store, settings);
        Assert.True(settings.EstimateMissingRpe);
        UndoSnapshot.Restore("{\"Workouts\":[],\"AcuteDays\":7,\"ChronicDays\":28}", store, settings);
        Assert.True(settings.EstimateMissingRpe);
    }
}
