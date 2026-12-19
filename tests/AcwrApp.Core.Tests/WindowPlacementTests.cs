using AcwrApp.Core;

namespace AcwrApp.Core.Tests;

public sealed class WindowPlacementTests
{
    private static string TempFile() => Path.Combine(Path.GetTempPath(), "acwr-place-" + Guid.NewGuid().ToString("N"), "restart-window.json");

    [Fact]
    public void RoundTripsAndIsTakenOnce()
    {
        var path = TempFile();
        var now = new DateTime(2026, 12, 19, 19, 0, 0, DateTimeKind.Utc);
        new WindowPlacement(true, 120, -5, 1300, 820, false, now).Save(path);
        var p = WindowPlacement.Take(path, now.AddSeconds(20));
        Assert.Equal(new WindowPlacement(true, 120, -5, 1300, 820, false, now), p);
        Assert.False(File.Exists(path));
        Assert.Null(WindowPlacement.Take(path, now.AddSeconds(30)));
    }

    [Fact]
    public void IgnoresStaleOrBrokenFiles()
    {
        var now = new DateTime(2026, 12, 19, 19, 0, 0, DateTimeKind.Utc);
        var stale = TempFile();
        new WindowPlacement(true, 0, 0, 1300, 820, true, now).Save(stale);
        Assert.Null(WindowPlacement.Take(stale, now.AddMinutes(30))); // a restart that never happened
        Assert.False(File.Exists(stale));

        var broken = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(broken)!);
        File.WriteAllText(broken, "{not json");
        Assert.Null(WindowPlacement.Take(broken, now));
        Assert.False(File.Exists(broken));

        var empty = TempFile();
        new WindowPlacement(true, null, null, 0, 0, false, now).Save(empty);
        Assert.Null(WindowPlacement.Take(empty, now));
    }

    [Fact]
    public void KeepsAMinimizedWindowWithoutAPosition()
    {
        var path = TempFile();
        var now = DateTime.UtcNow;
        new WindowPlacement(true, null, null, 1300, 820, false, now).Save(path);
        var p = WindowPlacement.Take(path, now)!;
        Assert.True(p.Open);
        Assert.Null(p.X);
    }
}
