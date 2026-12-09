using System.IO.Compression;
using AcwrApp.Core.Backup;
using AcwrApp.Thumbnails;

namespace AcwrApp.Core.Tests;

public class ThumbnailTests
{
    private static byte[] Backup(int rides, int gym)
    {
        var w = Enumerable.Range(0, rides).Select(i => new Workout { Source = WorkoutSource.Garmin, TypeKey = "road_biking", StartLocal = new DateTime(2026, 1, 1).AddHours(i) })
            .Concat(Enumerable.Range(0, gym).Select(i => new Workout { Source = WorkoutSource.Garmin, TypeKey = "strength_training", StartLocal = new DateTime(2026, 2, 1).AddHours(i) }));
        using var ms = new MemoryStream();
        DataBackup.Write(ms, w, new AppSettings(), new TrackStore(Path.GetTempPath()), DateTime.UtcNow, "PC");
        return ms.ToArray();
    }

    private static int? ReadRides(byte[] file) =>
        BackupSummary.ReadRides(file.Length, (offset, count) => file.AsSpan((int)offset, count).ToArray());

    [Fact]
    public void ReadsTheRideCountFromTheEndOfTheFile()
    {
        Assert.Equal(412, ReadRides(Backup(412, 30)));
        Assert.Equal(0, ReadRides(Backup(0, 3)));
    }

    [Fact]
    public void OtherFilesHaveNoCount()
    {
        Assert.Null(ReadRides(Array.Empty<byte>()));
        Assert.Null(ReadRides(new byte[100]));
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true)) { z.CreateEntry("a.fit"); z.Comment = "made by something else"; }
        Assert.Null(ReadRides(ms.ToArray()));
        Assert.Null(BackupSummary.ParseRides("acwr-backup;rides=-3"));
        Assert.Equal(7, BackupSummary.ParseRides("acwr-backup;workouts=9;rides=7"));
    }

    [Theory]
    [InlineData(32)]
    [InlineData(96)]
    [InlineData(256)]
    [InlineData(512)]
    public void DrawsTheNumberInTheBand(int size)
    {
        var withCount = ThumbnailRenderer.Render(size, 412);
        var plain = ThumbnailRenderer.Render(size, null);
        Assert.Equal(size * size * 4, withCount.Length);
        // The band (bottom quarter of the page) has white text in one and the plain arrow icon in the other.
        int Bright(byte[] px) => Enumerable.Range(size * 72 / 100, size * 22 / 100).Sum(y =>
            Enumerable.Range(size / 5, size * 3 / 5).Count(x => px[(y * size + x) * 4] > 200 && px[(y * size + x) * 4 + 3] > 200));
        Assert.True(Bright(withCount) > 0);
        Assert.NotEqual(Bright(withCount), Bright(plain));
        // Premultiplied: no channel is brighter than its alpha.
        for (int i = 0; i < withCount.Length; i += 4)
            Assert.True(withCount[i] <= withCount[i + 3] + 1 && withCount[i + 1] <= withCount[i + 3] + 1 && withCount[i + 2] <= withCount[i + 3] + 1);
    }

    [Fact]
    public void BigNumbersFitTheBand()
    {
        var px = ThumbnailRenderer.Render(256, 123456);
        // Nothing white outside the page's sides (x 40–216).
        for (int y = 176; y < 246; y++)
            foreach (var x in new[] { 30, 225 })
                Assert.True(px[(y * 256 + x) * 4 + 3] < 10 || px[(y * 256 + x) * 4] < 200);
    }
}
