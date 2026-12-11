using AcwrApp.Core;
using AcwrApp.Core.Import;
using Dynastream.Fit;
using DateTime = System.DateTime;

namespace AcwrApp.Core.Tests;

public class FitImporterTests
{
    /// <summary>Writes a minimal activity file: file_id, one session and an activity with a local timestamp.</summary>
    internal static byte[] MakeFit(DateTime startUtc, TimeSpan utcOffset, float timerSeconds, float? tss, byte? workoutRpe)
    {
        using var ms = new MemoryStream();
        var enc = new Encode(ProtocolVersion.V20);
        enc.Open(ms);

        var fileId = new FileIdMesg();
        fileId.SetType(Dynastream.Fit.File.Activity);
        fileId.SetManufacturer(Manufacturer.Garmin);
        fileId.SetProduct(1);
        fileId.SetSerialNumber(12345);
        fileId.SetTimeCreated(new Dynastream.Fit.DateTime(startUtc));
        enc.Write(fileId);

        var end = startUtc.AddSeconds(timerSeconds + 60);
        var session = new SessionMesg();
        session.SetTimestamp(new Dynastream.Fit.DateTime(end));
        session.SetStartTime(new Dynastream.Fit.DateTime(startUtc));
        session.SetTotalTimerTime(timerSeconds);
        session.SetTotalElapsedTime(timerSeconds + 60);
        session.SetSport(Sport.Cycling);
        session.SetSubSport(SubSport.Track);
        session.SetAvgHeartRate(150);
        session.SetNormalizedPower(240);
        if (tss is { } t) session.SetTrainingStressScore(t);
        if (workoutRpe is { } r) session.SetWorkoutRpe(r);
        enc.Write(session);

        var endFit = new Dynastream.Fit.DateTime(end);
        var activity = new ActivityMesg();
        activity.SetTimestamp(endFit);
        activity.SetLocalTimestamp((uint)(endFit.GetTimeStamp() + (long)utcOffset.TotalSeconds));
        activity.SetNumSessions(1);
        enc.Write(activity);

        enc.Close();
        return ms.ToArray();
    }

    [Fact]
    public void ReadsSessionSummaryInLocalTime()
    {
        var bytes = MakeFit(new DateTime(2026, 12, 6, 16, 0, 0, DateTimeKind.Utc), TimeSpan.FromHours(-8), 3600, 85.5f, 60);
        var w = Assert.Single(FitImporter.Read(bytes, "18123456789_ACTIVITY.fit"));

        Assert.Equal(WorkoutSource.FitFile, w.Source);
        Assert.Equal(new DateTime(2026, 12, 6, 8, 0, 0), w.StartLocal); // 16:00 UTC is 08:00 in San Diego
        Assert.Equal(3600, w.DurationSeconds, 1);
        Assert.Equal(85.5, w.Tss!.Value, 1);
        Assert.Equal(240, w.NormalizedPower);
        Assert.Equal(6, w.GarminRpe);
        Assert.Equal("track_cycling", w.TypeKey);
        Assert.Equal(18123456789, w.GarminActivityId);
    }

    [Fact]
    public void FileWithoutTssStillImports()
    {
        var bytes = MakeFit(new DateTime(2026, 12, 6, 16, 0, 0, DateTimeKind.Utc), TimeSpan.Zero, 1800, null, null);
        var w = Assert.Single(FitImporter.Read(bytes, "spin.fit"));
        Assert.Null(w.Tss);
        Assert.Null(w.GarminActivityId);
    }

    [Fact]
    public void WorksOutNormalizedPowerFromRecordsWhenTheSessionLacksIt()
    {
        var start = new DateTime(2026, 12, 6, 16, 0, 0, DateTimeKind.Utc);
        using var ms = new MemoryStream();
        var enc = new Encode(ProtocolVersion.V20);
        enc.Open(ms);
        var fileId = new FileIdMesg();
        fileId.SetType(Dynastream.Fit.File.Activity);
        fileId.SetManufacturer(Manufacturer.Development);
        fileId.SetTimeCreated(new Dynastream.Fit.DateTime(start));
        enc.Write(fileId);
        for (int i = 0; i < 600; i++)
        {
            var r = new RecordMesg();
            r.SetTimestamp(new Dynastream.Fit.DateTime(start.AddSeconds(i)));
            r.SetPower(250);
            enc.Write(r);
        }
        var session = new SessionMesg();
        session.SetTimestamp(new Dynastream.Fit.DateTime(start.AddSeconds(600)));
        session.SetStartTime(new Dynastream.Fit.DateTime(start));
        session.SetTotalTimerTime(600);
        session.SetTotalElapsedTime(600);
        session.SetSport(Sport.Cycling);
        enc.Write(session);
        enc.Close();

        var w = Assert.Single(FitImporter.Read(ms.ToArray(), "trainer.fit"));
        Assert.Equal(250, w.NormalizedPower!.Value, 3);
        Assert.Equal(250, w.AveragePower!.Value, 3);
        Assert.Equal(250, w.PowerCurve![60], 1);
        Assert.Equal(250, w.PowerCurve![600], 1);
        Assert.Null(w.Tss);
        TssEstimator.Apply(new[] { w }, 250);
        Assert.Equal(100.0 / 6, w.EffectiveTss!.Value, 3); // 10 minutes at FTP
    }

    [Fact]
    public void RejectsNonFitData() =>
        Assert.Throws<InvalidDataException>(() => FitImporter.Read("hello, not a fit file"u8.ToArray(), "x.fit"));

    [Theory]
    [InlineData("Cycling", "Track", "track_cycling")]
    [InlineData("Cycling", "IndoorCycling", "indoor_cycling")]
    [InlineData("Running", "Generic", "running")]
    [InlineData("Training", "StrengthTraining", "strength_training")]
    [InlineData("Rowing", "Generic", "rowing")]
    public void TypeKeys(string sport, string sub, string expected) => Assert.Equal(expected, FitImporter.TypeKey(sport, sub));
}
