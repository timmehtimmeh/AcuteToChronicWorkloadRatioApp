namespace AcwrApp.Core.Tests;

public sealed class ShortWorkoutRpeTests
{
    private static Workout W(double minutes, int? rpe = null, int? watch = null, int? strava = null) => new()
    {
        StartLocal = new DateTime(2026, 12, 17, 9, 0, 0), DurationSeconds = minutes * 60, TypeKey = "cycling",
        Rpe = rpe, GarminRpe = watch, StravaRpe = strava,
    };

    [Fact]
    public void ShortWorkoutsWithoutAnRpeCountAsOne()
    {
        var shortOne = W(6);
        var longOne = W(45);
        var exactlyTen = W(10);
        ShortWorkoutRpe.Apply(new[] { shortOne, longOne, exactlyTen }, 10);
        Assert.Equal(1, shortOne.EffectiveRpe);
        Assert.True(shortOne.RpeFromShortRule);
        Assert.Equal(6, shortOne.SessionRpeLoad);   // 1 × 6 minutes
        Assert.Null(longOne.EffectiveRpe);
        Assert.Null(exactlyTen.EffectiveRpe);       // "under 10 minutes": 10 itself isn't
    }

    [Fact]
    public void AnyOtherRpeComesFirst()
    {
        var yours = W(5, rpe: 6);
        var watch = W(5, watch: 4);
        var strava = W(5, strava: 3);
        ShortWorkoutRpe.Apply(new[] { yours, watch, strava }, 10);
        Assert.Equal(6, yours.EffectiveRpe);
        Assert.Equal(4, watch.EffectiveRpe);
        Assert.Equal(3, strava.EffectiveRpe);
        Assert.False(yours.RpeFromShortRule || watch.RpeFromShortRule || strava.RpeFromShortRule);
        Assert.Equal(0, ShortWorkoutRpe.CountWithoutRpe(new[] { yours, watch, strava }, 10));
    }

    [Fact]
    public void TurningItOffOrChangingTheMinutesUndoesIt()
    {
        var w = W(8);
        ShortWorkoutRpe.Apply(new[] { w }, 10);
        Assert.Equal(1, w.EffectiveRpe);
        ShortWorkoutRpe.Apply(new[] { w }, 5);
        Assert.Null(w.EffectiveRpe);
        ShortWorkoutRpe.Apply(new[] { w }, 10);
        ShortWorkoutRpe.Apply(new[] { w }, null);
        Assert.Null(w.EffectiveRpe);
        w.Rpe = null;
        Assert.Null(w.Rpe); // it never wrote into your own RPE
    }

    [Fact]
    public void LeavesOutPlannedRidesRestDaysAndRemovedOnes()
    {
        var planned = W(5); planned.Source = WorkoutSource.Planned;
        var removed = W(5); removed.IsDeleted = true;
        var empty = W(0);
        ShortWorkoutRpe.Apply(new[] { planned, removed, empty }, 10);
        Assert.Null(planned.AutoRpe);
        Assert.Null(empty.AutoRpe);
        Assert.Equal(0, ShortWorkoutRpe.CountWithoutRpe(new[] { planned, removed, empty }, 10));
    }

    [Fact]
    public void ItIsNeverSaved()
    {
        var w = W(5);
        ShortWorkoutRpe.Apply(new[] { w }, 10);
        var json = System.Text.Json.JsonSerializer.Serialize(w);
        Assert.DoesNotContain("AutoRpe", json);
    }
}

public sealed class ShortWorkoutRpeUndoTests
{
    [Fact]
    public void UndoPutsTheRuleBack()
    {
        var store = new WorkoutStore(Path.Combine(Path.GetTempPath(), "acwr-undo-" + Guid.NewGuid().ToString("N") + ".json"));
        var settings = new AppSettings { ShortWorkoutRpeOn = true, ShortWorkoutMinutes = 10 };
        var before = UndoSnapshot.Capture(store, settings);
        settings.ShortWorkoutRpeOn = false;
        settings.ShortWorkoutMinutes = 5;
        UndoSnapshot.Restore(before, store, settings);
        Assert.True(settings.ShortWorkoutRpeOn);
        Assert.Equal(10, settings.ShortWorkoutMinutes);

        // A snapshot from before the rule existed leaves it alone.
        UndoSnapshot.Restore("{\"Workouts\":[],\"AcuteDays\":7,\"ChronicDays\":28}", store, settings);
        Assert.True(settings.ShortWorkoutRpeOn);
        Assert.Equal(10, settings.ShortWorkoutMinutes);
    }
}
