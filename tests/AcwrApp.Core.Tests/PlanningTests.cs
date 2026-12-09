using AcwrApp.Core;

namespace AcwrApp.Core.Tests;

public class PlanningTests
{
    private static readonly DateOnly Today = new(2026, 12, 8);

    /// <summary>Six weeks of one ride a day: 60 min, RPE 5 (session RPE 300), 100 TSS. Ratios sit at 1.0.</summary>
    private static List<Workout> SteadyHistory(int days = 42, double tss = 100, int rpe = 5) =>
        Enumerable.Range(1, days).Select(i => new Workout
        {
            Source = WorkoutSource.Garmin,
            StartLocal = Today.AddDays(-i).ToDateTime(new TimeOnly(8, 0)),
            DurationSeconds = 3600,
            Tss = tss,
            Rpe = rpe,
        }).ToList();

    private static Workout Plan(DateOnly date, double tss, int rpe, int minutes = 60) => new()
    {
        Source = WorkoutSource.Planned,
        StartLocal = date.ToDateTime(new TimeOnly(8, 0)),
        DurationSeconds = minutes * 60,
        TssOverride = tss,
        Rpe = rpe,
        Name = "Planned",
        TypeKey = "road_biking",
    };

    [Fact]
    public void PlannedRidesDontCountTowardsTheRatio()
    {
        var all = SteadyHistory();
        var before = AcwrCalculator.Compute(all, LoadMetric.Tss, new AcwrOptions(), Today);
        all.Add(Plan(Today, 500, 9));
        all.Add(Plan(Today.AddDays(-3), 500, 9)); // even a planned ride in the past
        var after = AcwrCalculator.Compute(all, LoadMetric.Tss, new AcwrOptions(), Today);
        Assert.Equal(before[^1].Ratio, after[^1].Ratio);
    }

    [Fact]
    public void ProjectionIncludesPlansPassedAsExtra()
    {
        var all = SteadyHistory();
        var plan = Plan(Today, 300, 8);
        var projected = AcwrCalculator.Compute(all, LoadMetric.Tss, new AcwrOptions(), Today, extra: new[] { plan });
        Assert.True(projected[^1].Ratio > 1.3);
    }

    [Fact]
    public void StoreKeepsPlansApartAndMarksThemDone()
    {
        var store = new WorkoutStore(Path.GetTempFileName());
        var plan = Plan(Today, 100, 5);
        store.Add(plan);
        Assert.Empty(store.Live);
        Assert.Single(store.Planned);
        Assert.Equal(PlanStatus.Upcoming, store.StatusOf(plan, Today));
        Assert.Equal(PlanStatus.Missed, store.StatusOf(plan, Today.AddDays(1)));

        // A sync bringing in a ride at the same time must not merge into the plan.
        store.Merge(new[] { new Workout { Source = WorkoutSource.Garmin, GarminActivityId = 5, StartLocal = plan.StartLocal, DurationSeconds = 3600 } });
        Assert.Single(store.Live);
        Assert.Single(store.Planned);
        Assert.Equal(PlanStatus.Done, store.StatusOf(plan, Today.AddDays(1)));

        plan.PlanSkipped = true;
        Assert.Equal(PlanStatus.Done, store.StatusOf(plan, Today)); // done wins over skipped
    }

    [Fact]
    public void PlanKeepsBothRatiosGreenAndAvoidsThreeHardDays()
    {
        var all = SteadyHistory();
        var plan = RidePlanner.Suggest(all, Today, new PlanRequest(Today.AddDays(1), 7), new AcwrOptions());

        Assert.Equal(7, plan.Days.Count);
        Assert.All(plan.Days, d =>
        {
            Assert.NotNull(d.Suggestion);
            Assert.InRange(d.RpeRatio!.Value, 0.8, 1.3);
            Assert.InRange(d.TssRatio!.Value, 0.8, 1.3);
        });
        for (int i = 2; i < 7; i++)
            Assert.False(plan.Days[i].Suggestion!.IsHard && plan.Days[i - 1].Suggestion!.IsHard && plan.Days[i - 2].Suggestion!.IsHard);
    }

    [Fact]
    public void AWeekPlanIncludesARestDayAndAtMostThreeHardDays()
    {
        // The history rides every single day, so the plan has to bring in a day off.
        var plan = RidePlanner.Suggest(SteadyHistory(), Today, new PlanRequest(Today.AddDays(1), 7), new AcwrOptions());
        Assert.Contains(plan.Days, d => d.Suggestion!.IsRest);
        Assert.True(plan.Days.Count(d => d.Suggestion!.IsHard) <= 3);
    }

    [Fact]
    public void PlanWorksWithRollingAveragesToo()
    {
        var plan = RidePlanner.Suggest(SteadyHistory(), Today, new PlanRequest(Today, 5),
            new AcwrOptions(Method: AcwrMethod.RollingAverage));
        Assert.All(plan.Days, d => Assert.InRange(d.TssRatio!.Value, 0.8, 1.3));
    }

    [Fact]
    public void AfterABigBlockThePlanEasesOff()
    {
        var all = SteadyHistory();
        // Last 5 days were very hard.
        foreach (var w in all.Where(w => w.Date >= Today.AddDays(-5))) { w.Tss = 220; w.Rpe = 8; w.DurationSeconds = 7200; }
        var plan = RidePlanner.Suggest(all, Today, new PlanRequest(Today, 3), new AcwrOptions());
        var first = plan.Days[0].Suggestion!;
        Assert.True(first.IsRest || first.Tss < 60, $"suggested {first.Label}");
    }

    [Fact]
    public void DaysWithAPlannedRideKeepIt()
    {
        var all = SteadyHistory();
        all.Add(Plan(Today.AddDays(2), 120, 7, 90));
        var plan = RidePlanner.Suggest(all, Today, new PlanRequest(Today.AddDays(1), 3), new AcwrOptions());

        Assert.Null(plan.Days[1].Suggestion);
        Assert.Single(plan.Days[1].AlreadyPlanned);
        Assert.NotNull(plan.Days[0].Suggestion);
    }

    [Fact]
    public void NoHistoryGivesANote()
    {
        var plan = RidePlanner.Suggest(Array.Empty<Workout>(), Today, new PlanRequest(Today, 3), new AcwrOptions());
        Assert.NotEmpty(plan.Notes);
    }

    [Fact]
    public void CatalogTssFollowsIntensityFactor()
    {
        var endurance90 = RideCatalog.All.Single(o => o.Name == "Endurance" && o.Minutes == 90);
        Assert.Equal(1.5 * 0.68 * 0.68 * 100, endurance90.Tss, 6);
        Assert.Equal(270, endurance90.SessionRpe);
        var w = endurance90.ToPlannedWorkout(Today);
        Assert.True(w.IsPlanned);
        Assert.Equal(69, w.EffectiveTss);
        Assert.Equal(270, w.SessionRpeLoad);
    }
}

public class RideCheckTests
{
    private static readonly DateOnly Today = new(2026, 12, 8);

    private static List<Workout> Steady() =>
        Enumerable.Range(1, 42).Select(i => new Workout
        {
            Source = WorkoutSource.Garmin,
            StartLocal = Today.AddDays(-i).ToDateTime(new TimeOnly(8, 0)),
            DurationSeconds = 3600,
            Tss = 100,
            Rpe = 5,
        }).ToList();

    [Fact]
    public void ANormalRideIsAGo()
    {
        var r = RideCheck.Check(Steady(), Today, Today.AddDays(1), tss: 110, rpe: 5, minutes: 65, new AcwrOptions());
        Assert.Equal(CheckVerdict.Go, r.Verdict);
        Assert.Null(r.Alternative);
    }

    [Fact]
    public void ABigRideIsANoGoWithAGreenAlternative()
    {
        var r = RideCheck.Check(Steady(), Today, Today.AddDays(1), tss: 400, rpe: 9, minutes: 240, new AcwrOptions());
        Assert.Equal(CheckVerdict.NoGo, r.Verdict);
        Assert.NotNull(r.Alternative);
        Assert.False(r.Alternative!.IsRest);
        Assert.InRange(r.AlternativeTssRatio!.Value, 0.8, 1.3);
        Assert.InRange(r.AlternativeRpeRatio!.Value, 0.8, 1.3);
        Assert.Contains("No go", r.Summary);

        var tss = r.Metrics.Single(m => m.Metric == LoadMetric.Tss);
        Assert.True(tss.Ratio > 1.3);
        Assert.True(tss.MaxLoad > 100 && tss.MaxLoad < 400);
        Assert.True(r.Alternative.Tss <= tss.MaxLoad);
    }

    /// <summary>
    /// The case from the app: a TSS under the TSS limit, but the session-RPE load such a ride brings would push the
    /// session-RPE ratio over. The message's limit has to account for both, and checking that limit has to be a go.
    /// </summary>
    [Fact]
    public void TheStatedLimitAccountsForBothRatiosAndPasses()
    {
        // A month of steady 100 TSS / RPE 5 hours, then a week that felt harder than its TSS (RPE 6.5).
        var all = Enumerable.Range(1, 42).Select(i => new Workout
        {
            Source = WorkoutSource.Garmin,
            StartLocal = Today.AddDays(-i).ToDateTime(new TimeOnly(8, 0)),
            DurationSeconds = 3600,
            Tss = 100,
            Rpe = i <= 7 ? 7 : 5,
        }).ToList();
        var opt = new AcwrOptions();
        var day = Today.AddDays(1);

        var tssMax = RideCheck.Check(all, Today, day, tss: 1000, rpe: null, minutes: null, opt)
            .Metrics.Single(m => m.Metric == LoadMetric.Tss).MaxLoad;
        // Just under the TSS-only limit: the TSS ratio is fine, the estimated session-RPE ratio isn't.
        var r = RideCheck.Check(all, Today, day, tss: Math.Floor(tssMax) - 1, rpe: null, minutes: null, opt);
        Assert.Equal(CheckVerdict.NoGo, r.Verdict);
        Assert.True(r.Metrics.Single(m => m.Metric == LoadMetric.Tss).Ratio <= 1.3);
        Assert.True(r.Metrics.Single(m => m.Metric == LoadMetric.SessionRpe).Ratio > 1.3);
        Assert.NotNull(r.LimitTss);
        Assert.True(r.LimitTss < tssMax - 5, $"limit {r.LimitTss} vs TSS-only {tssMax}");
        Assert.Contains("usually comes with about", r.Summary);
        Assert.Contains($"about {Math.Floor(r.LimitTss!.Value):0} TSS", r.Summary);

        // What the message says is the most really is a go, and a bit more isn't.
        Assert.NotEqual(CheckVerdict.NoGo, RideCheck.Check(all, Today, day, tss: Math.Floor(r.LimitTss.Value), rpe: null, minutes: null, opt).Verdict);
        Assert.Equal(CheckVerdict.NoGo, RideCheck.Check(all, Today, day, tss: Math.Floor(r.LimitTss.Value) + 3, rpe: null, minutes: null, opt).Verdict);
    }

    [Fact]
    public void WithAnRpeTheLimitIsInMinutesAndPasses()
    {
        var all = Steady();
        var opt = new AcwrOptions();
        var day = Today.AddDays(1);
        var r = RideCheck.Check(all, Today, day, tss: null, rpe: 8, minutes: 300, opt);
        Assert.Equal(CheckVerdict.NoGo, r.Verdict);
        Assert.NotNull(r.LimitMinutes);
        Assert.Contains("at RPE 8", r.Summary);
        int ok = (int)Math.Floor(r.LimitMinutes!.Value);
        Assert.NotEqual(CheckVerdict.NoGo, RideCheck.Check(all, Today, day, tss: null, rpe: 8, minutes: ok, opt).Verdict);
        Assert.Equal(CheckVerdict.NoGo, RideCheck.Check(all, Today, day, tss: null, rpe: 8, minutes: ok + 5, opt).Verdict);
    }

    [Fact]
    public void MaxLoadLandsExactlyOnTheLimit()
    {
        var all = Steady();
        var r = RideCheck.Check(all, Today, Today.AddDays(1), tss: 400, rpe: null, minutes: null, new AcwrOptions());
        var max = r.Metrics.Single(m => m.Metric == LoadMetric.Tss).MaxLoad;
        var atMax = RideCheck.Check(all, Today, Today.AddDays(1), tss: max, rpe: null, minutes: null, new AcwrOptions());
        Assert.Equal(1.3, atMax.Metrics.Single(m => m.Metric == LoadMetric.Tss).Ratio!.Value, 3);
    }

    [Fact]
    public void FillsInTheMissingMetricFromHistory()
    {
        // History: 300 session-RPE per 100 TSS, so 120 TSS ≈ 360 session RPE.
        var r = RideCheck.Check(Steady(), Today, Today.AddDays(1), tss: 120, rpe: null, minutes: null, new AcwrOptions());
        var srpe = r.Metrics.Single(m => m.Metric == LoadMetric.SessionRpe);
        Assert.True(srpe.Evaluated);
        Assert.True(srpe.LoadEstimated);
        Assert.Equal(360, srpe.Load, 6);
    }

    [Fact]
    public void ARecoverySpinAfterAWeekOffIsGoEasy()
    {
        var all = Steady().Where(w => w.Date < Today.AddDays(-7)).ToList();
        var r = RideCheck.Check(all, Today, Today, tss: 20, rpe: 2, minutes: 40, new AcwrOptions());
        Assert.Equal(CheckVerdict.GoEasy, r.Verdict);
    }

    [Fact]
    public void PlannedRidesBeforeTheDayCount()
    {
        var all = Steady();
        var normal = RideCheck.Check(all, Today, Today.AddDays(2), tss: 130, rpe: 6, minutes: 75, new AcwrOptions());
        Assert.Equal(CheckVerdict.Go, normal.Verdict);

        // With two big planned days just before, the same ride goes red.
        all.Add(RideCatalog.All.Single(o => o.Name == "Long endurance" && o.Minutes == 240).ToPlannedWorkout(Today));
        all.Add(RideCatalog.All.Single(o => o.Name == "Hard group ride" && o.Minutes == 150).ToPlannedWorkout(Today.AddDays(1)));
        var after = RideCheck.Check(all, Today, Today.AddDays(2), tss: 130, rpe: 6, minutes: 75, new AcwrOptions());
        Assert.NotEqual(CheckVerdict.Go, after.Verdict);
    }

    [Fact]
    public void NothingEnteredAsksForNumbers()
    {
        var r = RideCheck.Check(Steady(), Today, Today.AddDays(1), null, null, null, new AcwrOptions());
        Assert.Equal(CheckVerdict.NotEnoughData, r.Verdict);
    }
}

public class ReminderTests
{
    private static readonly DateOnly Day = new(2026, 12, 9);
    private static readonly TimeOnly Evening = new(19, 0);

    private static Workout Plan(string type = "road_biking") => new()
    {
        Source = WorkoutSource.Planned,
        StartLocal = Day.ToDateTime(new TimeOnly(8, 0)),
        DurationSeconds = 3600,
        Rpe = 5,
        TypeKey = type,
    };

    [Fact]
    public void RemindsOnTheEveningThenNextMorningThenStops()
    {
        var plan = Plan();
        var all = new List<Workout> { plan };

        Assert.Empty(ReminderRules.Due(all, Day.ToDateTime(new TimeOnly(18, 0)), Evening));

        var evening = Assert.Single(ReminderRules.Due(all, Day.ToDateTime(new TimeOnly(19, 5)), Evening));
        Assert.Equal(ReminderKind.SameDay, evening.Kind);
        ReminderRules.MarkSent(evening);
        Assert.Empty(ReminderRules.Due(all, Day.ToDateTime(new TimeOnly(22, 0)), Evening));

        Assert.Empty(ReminderRules.Due(all, Day.AddDays(1).ToDateTime(new TimeOnly(7, 0)), Evening));
        var morning = Assert.Single(ReminderRules.Due(all, Day.AddDays(1).ToDateTime(new TimeOnly(9, 30)), Evening));
        Assert.Equal(ReminderKind.NextMorning, morning.Kind);
        ReminderRules.MarkSent(morning);
        Assert.Empty(ReminderRules.Due(all, Day.AddDays(1).ToDateTime(new TimeOnly(20, 0)), Evening));
        Assert.Empty(ReminderRules.Due(all, Day.AddDays(2).ToDateTime(new TimeOnly(10, 0)), Evening));
    }

    [Fact]
    public void NoRemindersOnceDoneSkippedOrForRestDays()
    {
        var at = Day.ToDateTime(new TimeOnly(20, 0));
        var done = new List<Workout> { Plan(), new() { Source = WorkoutSource.Garmin, StartLocal = Day.ToDateTime(new TimeOnly(17, 0)), DurationSeconds = 3600 } };
        Assert.Empty(ReminderRules.Due(done, at, Evening));

        var skipped = Plan();
        skipped.PlanSkipped = true;
        Assert.Empty(ReminderRules.Due(new[] { skipped }, at, Evening));

        Assert.Empty(ReminderRules.Due(new[] { Plan("rest") }, at, Evening));
    }
}

public class RestDayTests
{
    private static readonly DateOnly Today = new(2026, 12, 8);

    private static List<Workout> Steady() =>
        Enumerable.Range(1, 42).Select(i => new Workout
        {
            Source = WorkoutSource.Garmin,
            StartLocal = Today.AddDays(-i).ToDateTime(new TimeOnly(8, 0)),
            DurationSeconds = 3600,
            Tss = 100,
            Rpe = 5,
        }).ToList();

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void PlanHasExactlyTheRequestedRestDays(int rest)
    {
        var plan = RidePlanner.Suggest(Steady(), Today, new PlanRequest(Today.AddDays(1), 7, 1.1, rest), new AcwrOptions());
        Assert.Equal(rest, plan.Days.Count(d => d.Suggestion!.IsRest));
    }

    [Fact]
    public void RestDaysAreSpreadToKeepTheRatioGreen()
    {
        var plan = RidePlanner.Suggest(Steady(), Today, new PlanRequest(Today.AddDays(1), 7, 1.1, 2), new AcwrOptions());
        Assert.All(plan.Days, d =>
        {
            Assert.InRange(d.RpeRatio!.Value, 0.8, 1.3);
            Assert.InRange(d.TssRatio!.Value, 0.8, 1.3);
        });
        var restIdx = plan.Days.Select((d, i) => (d, i)).Where(x => x.d.Suggestion!.IsRest).Select(x => x.i).ToList();
        Assert.True(restIdx[1] - restIdx[0] > 1, "two rest days back to back");
    }

    [Fact]
    public void AlreadyPlannedRestDaysCount()
    {
        var all = Steady();
        all.Add(RideCatalog.Rest.ToPlannedWorkout(Today.AddDays(2)));
        var plan = RidePlanner.Suggest(all, Today, new PlanRequest(Today.AddDays(1), 5, 1.1, 2), new AcwrOptions());
        Assert.Null(plan.Days[1].Suggestion);
        Assert.Equal(1, plan.Days.Count(d => d.Suggestion is { IsRest: true }));
    }

    [Fact]
    public void MoreRestDaysThanFreeDaysIsClampedWithANote()
    {
        var plan = RidePlanner.Suggest(Steady(), Today, new PlanRequest(Today.AddDays(1), 3, 1.1, 5), new AcwrOptions());
        Assert.All(plan.Days, d => Assert.True(d.Suggestion!.IsRest));
        Assert.Contains(plan.Notes, n => n.Contains("free"));
        Assert.Contains(plan.Notes, n => n.Contains("Not every day")); // three days off drops the ratio below 0.8
    }
}

public class ClearPlansTests
{
    [Fact]
    public void ClearsOnlyUpcomingPlansThatHaventHappened()
    {
        var today = new DateOnly(2026, 12, 8);
        var store = new WorkoutStore(Path.GetTempFileName());
        var past = RideCatalog.Rest.ToPlannedWorkout(today.AddDays(-2));
        var doneToday = RideCatalog.Rides.First().ToPlannedWorkout(today);
        var tomorrow = RideCatalog.Rides.First().ToPlannedWorkout(today.AddDays(1));
        var rest = RideCatalog.Rest.ToPlannedWorkout(today.AddDays(2));
        var recorded = new Workout { Source = WorkoutSource.Garmin, StartLocal = today.ToDateTime(new TimeOnly(7, 0)), DurationSeconds = 3600 };
        foreach (var w in new[] { past, doneToday, tomorrow, rest, recorded }) store.Add(w);

        Assert.Equal(2, store.UpcomingPlans(today).Count());
        Assert.Equal(2, store.ClearUpcomingPlans(today));
        Assert.Contains(past, store.All);
        Assert.Contains(doneToday, store.All);
        Assert.Contains(recorded, store.All);
        Assert.DoesNotContain(tomorrow, store.All);
        Assert.DoesNotContain(rest, store.All);
    }
}

public class UndoTests
{
    [Fact]
    public void UndoAndRedoWalkThroughSteps()
    {
        var h = new UndoHistory("a");
        h.Commit("b", "first");
        h.Commit("c", "second");
        Assert.Equal("second", h.UndoDescription);
        Assert.Equal(("b", "second"), h.Undo()!.Value);
        Assert.Equal(("a", "first"), h.Undo()!.Value);
        Assert.Null(h.Undo());
        Assert.Equal(("b", "first"), h.Redo()!.Value);
        Assert.Equal(("c", "second"), h.Redo()!.Value);
        Assert.False(h.CanRedo);
    }

    [Fact]
    public void ANewChangeClearsRedo()
    {
        var h = new UndoHistory("a");
        h.Commit("b", "x");
        h.Undo();
        h.Commit("z", "y");
        Assert.False(h.CanRedo);
        Assert.Equal(("a", "y"), h.Undo()!.Value);
    }

    [Fact]
    public void TypingInOneBoxIsOneStep()
    {
        var t = new DateTime(2026, 12, 8, 20, 0, 0);
        var h = new UndoHistory("", () => t);
        foreach (var text in new[] { "l", "le", "leg", "legs" }) { h.Commit(text, "notes", "w1:notes"); t = t.AddMilliseconds(300); }
        Assert.Equal(("", "notes"), h.Undo()!.Value);
        Assert.False(h.CanUndo);

        // After a pause, or with another key, it's a new step.
        var h2 = new UndoHistory("", () => t);
        h2.Commit("a", "notes", "k");
        t = t.AddSeconds(5);
        h2.Commit("ab", "notes", "k");
        h2.Commit("ab!", "rpe", null);
        h2.Undo(); h2.Undo();
        Assert.Equal("a", h2.Current);
    }

    [Fact]
    public void NoChangeNoStep()
    {
        var h = new UndoHistory("a");
        Assert.False(h.Commit("a", "nothing"));
        Assert.False(h.CanUndo);
    }

    [Fact]
    public void SnapshotRestoresWorkoutsAndSettingsButKeepsReminderCounts()
    {
        var store = new WorkoutStore(Path.GetTempFileName());
        var settings = new AppSettings { Ftp = 250 };
        var plan = RideCatalog.Rides.First().ToPlannedWorkout(new DateOnly(2026, 12, 9));
        store.Add(plan);
        var before = UndoSnapshot.Capture(store, settings);

        store.Add(new Workout { Source = WorkoutSource.Manual, StartLocal = new DateTime(2026, 12, 8, 12, 0, 0), DurationSeconds = 600, Rpe = 4 });
        settings.Ftp = 300;
        settings.Method = AcwrMethod.RollingAverage;
        plan.PlanRemindersSent = 1; // a reminder went out in between

        UndoSnapshot.Restore(before, store, settings);
        var restoredPlan = Assert.Single(store.All);
        Assert.Equal(plan.Id, restoredPlan.Id);
        Assert.Equal(1, restoredPlan.PlanRemindersSent);
        Assert.Equal(250, settings.Ftp);
        Assert.Equal(AcwrMethod.Ewma, settings.Method);
    }
}
