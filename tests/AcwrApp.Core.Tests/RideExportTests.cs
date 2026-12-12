using System.Xml.Linq;
using AcwrApp.Core.Export;
using AcwrApp.Core.Import;

namespace AcwrApp.Core.Tests;

public sealed class RideExportTests
{
    private static Workout Ride() => new()
    {
        Source = WorkoutSource.Garmin, GarminActivityId = 123456789, StartLocal = new DateTime(2026, 12, 11, 18, 53, 0),
        Name = "San Diego Road Cycling", TypeKey = "road_biking", DurationSeconds = 4080, DistanceMeters = 40800,
        Rpe = 3, Tss = 42, NormalizedPower = 175, IntensityFactor = 0.61, AverageHr = 138,
        PowerCurve = new Dictionary<int, double> { [5] = 820, [60] = 410, [300] = 260, [1200] = 210 },
        Notes = "HoP, \"easy\" spin",
    };

    [Theory]
    [InlineData("San Diego Road Cycling", "2026-12-11 San Diego Road Cycling.fit")]
    [InlineData("Track: 4×1k / flying 200", "2026-12-11 Track 4 1k flying 200.fit")]
    [InlineData("", "2026-12-11 Road biking.fit")]
    [InlineData("..", "2026-12-11 Road biking.fit")]
    public void FileNamesAreSafe(string name, string expected)
    {
        var w = Ride();
        w.Name = name;
        Assert.Equal(expected, RideExport.FileNameFor(w, "fit"));
    }

    [Fact]
    public void GpxHoldsTheTrackAndReadsBack()
    {
        var w = Ride();
        w.Name = "Fiesta Island <laps> & coffee";
        var track = Enumerable.Range(0, 50).Select(i => new GeoPoint(32.77 + i * 0.001, -117.22)).ToList();
        var gpx = RideExport.ToGpx(w, track);
        var doc = XDocument.Parse(gpx); // valid XML, names escaped
        XNamespace ns = "http://www.topografix.com/GPX/1/1";
        Assert.Equal("Fiesta Island <laps> & coffee", doc.Descendants(ns + "trk").Single().Element(ns + "name")!.Value);
        Assert.Equal(50, doc.Descendants(ns + "trkpt").Count());
        Assert.Equal("32.770000", doc.Descendants(ns + "trkpt").First().Attribute("lat")!.Value);
    }

    [Fact]
    public void CsvHasOneRowWithEverything()
    {
        var csv = RideExport.ToCsv(new[] { Ride() });
        var rows = CsvImporter.ParseRows(csv);
        Assert.Equal(2, rows.Count);
        Assert.Equal(RideExport.CsvColumns.Length, rows[1].Count);
        string Cell(string col) => rows[1][Array.IndexOf(RideExport.CsvColumns, col)];
        Assert.Equal("2026-12-11", Cell("Date"));
        Assert.Equal("18:53", Cell("Start"));
        Assert.Equal("1:08:00", Cell("Duration"));
        Assert.Equal("40.80", Cell("Distance (km)"));
        Assert.Equal("3", Cell("RPE"));
        Assert.Equal("you", Cell("RPE from"));
        Assert.Equal("204", Cell("Session RPE load")); // 3 × 68 min
        Assert.Equal("42", Cell("TSS"));
        Assert.Equal("820", Cell("Best 5 s (W)"));
        Assert.Equal("", Cell("Best 60 min (W)"));
        Assert.Equal("123456789", Cell("Garmin activity ID"));
        Assert.Equal("HoP, \"easy\" spin", Cell("Notes")); // quoted and read back intact
    }

    [Fact]
    public void ACellThatLooksLikeAFormulaStaysText()
    {
        var w = Ride();
        w.Notes = "=HYPERLINK(\"http://example.com\")";
        var rows = CsvImporter.ParseRows(RideExport.ToCsv(new[] { w }));
        Assert.StartsWith("'=", rows[1][^1]);
    }
}
