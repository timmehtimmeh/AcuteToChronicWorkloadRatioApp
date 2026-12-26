using AcwrApp.Core;

namespace AcwrApp.Core.Tests;

public sealed class BringBackRemovedTests
{
    private static readonly DateTime Start = new(2026, 12, 24, 9, 30, 0);

    private static WorkoutStore StoreWithRemovedHike(out Workout hike)
    {
        var store = new WorkoutStore(Path.Combine(Path.GetTempPath(), "acwr-back-" + Guid.NewGuid().ToString("N") + ".json"));
        hike = new Workout
        {
            Source = WorkoutSource.Garmin, GarminActivityId = 4242, StartLocal = Start, DurationSeconds = 7200,
            TypeKey = "hiking", Name = "Cowles Mountain", Rpe = 4, Notes = "windy", HasTrack = true, TrackFetched = true,
        };
        store.Merge(new[] { hike });
        hike.IsDeleted = true; // the trash button
        return store;
    }

    /// <summary>The same hike from its FIT file: no Garmin ID in the name, a start a few seconds off.</summary>
    private static Workout FromFile() => new()
    {
        Source = WorkoutSource.FitFile, StartLocal = Start.AddSeconds(4), DurationSeconds = 7190, TypeKey = "hiking",
        Name = "Hiking", AverageHr = 121, PendingTrack = new List<GeoPoint> { new(32.8, -117.0), new(32.81, -117.01) },
    };

    [Fact]
    public void ASyncStillLeavesItOut()
    {
        var store = StoreWithRemovedHike(out var hike);
        var r = store.Merge(new[] { new Workout { Source = WorkoutSource.Garmin, GarminActivityId = 4242, StartLocal = Start, DurationSeconds = 7200, TypeKey = "hiking" } });
        Assert.Equal(1, r.SkippedDeleted);
        Assert.True(hike.IsDeleted);
        Assert.Equal(1, store.Merge(new[] { FromFile() }, fillGapsOnly: true).SkippedDeleted); // an auto-import folder
        Assert.True(hike.IsDeleted);
    }

    [Fact]
    public void AFileYouPickBringsItBack()
    {
        var store = StoreWithRemovedHike(out var hike);
        var file = FromFile();
        var r = store.Merge(new[] { file }, bringBackRemoved: true);
        Assert.Equal(new MergeResult(0, 0, 0, 1), r);
        Assert.False(hike.IsDeleted);
        Assert.Single(store.Live);
        // What you'd entered is still there, and the file's numbers come in.
        Assert.Equal(4, hike.Rpe);
        Assert.Equal("windy", hike.Notes);
        Assert.Equal(121, hike.AverageHr);
        Assert.Equal(4242, hike.GarminActivityId);
        Assert.Null(file.PendingTrack); // the saved track is still there: nothing new to write

        // Importing the file again just matches it.
        Assert.Equal(1, store.Merge(new[] { FromFile() }, bringBackRemoved: true).Updated);
        Assert.Single(store.Live);
    }

    [Fact]
    public void ATrackFromTheFileIsKeptWhenThereWasNone()
    {
        var store = StoreWithRemovedHike(out var hike);
        hike.HasTrack = false;
        var file = FromFile();
        store.Merge(new[] { file }, bringBackRemoved: true);
        Assert.False(hike.IsDeleted);
        Assert.NotNull(hike.PendingTrack ?? file.PendingTrack);
    }
}
