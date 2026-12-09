using AcwrApp.Core;

namespace AcwrApp.Core.Tests;

public class PowerModelTests
{
    private static double OmPd(double cp, double w, double pmax, double a, double t)
    {
        double p = w / t * (1 - Math.Exp(-t * (pmax - cp) / w)) + cp;
        return t > 1800 ? p - a * Math.Log(t / 1800) : p;
    }

    private static List<CurvePoint> Curve(double cp, double w, double pmax, double a, Func<int, double>? factor = null) =>
        PowerCurve.Durations.Select(d => new CurvePoint(d, OmPd(cp, w, pmax, a, d) * (factor?.Invoke(d) ?? 1))).ToList();

    [Fact]
    public void RecoversTheParametersOfAPerfectCurve()
    {
        var m = PowerModel.Fit(Curve(270, 20000, 1150, 30))!;
        Assert.InRange(m.Cp, 265, 275);
        Assert.InRange(m.WPrime, 18000, 22000);
        Assert.InRange(m.Pmax, 1120, 1180);
        Assert.InRange(m.A, 25, 35);
        Assert.True(m.TypicalErrorPercent < 1);
    }

    [Fact]
    public void FollowsTheBestEffortsNotTheSoftOnes()
    {
        // Every third duration was never ridden all-out (10–20% below the limit).
        var rng = new Random(4);
        var pts = Curve(270, 20000, 1150, 30, d => Array.IndexOf(PowerCurve.Durations, d) % 3 == 1 ? 0.8 + rng.NextDouble() * 0.1 : 1);
        var m = PowerModel.Fit(pts)!;
        Assert.InRange(m.Cp, 258, 280);
        // The curve hugs the all-out points: none of them sits far above it.
        foreach (var p in pts.Where((_, i) => i % 3 != 1))
            Assert.True(p.Watts <= m.PowerAt(p.Seconds) * 1.05, $"{p.Seconds}s: {p.Watts:0} vs {m.PowerAt(p.Seconds):0}");
    }

    [Fact]
    public void IsSmoothAndFallsWithDuration()
    {
        var m = PowerModel.Fit(Curve(250, 18000, 1000, 25))!;
        var s = m.Sample(14400);
        for (int i = 1; i < s.Count; i++) Assert.True(s[i].Watts <= s[i - 1].Watts + 1e-6);
    }

    [Fact]
    public void WithoutLongRidesThereIsNoFade()
    {
        var pts = Curve(260, 20000, 1100, 0).Where(p => p.Seconds <= 1800).ToList();
        var m = PowerModel.Fit(pts)!;
        Assert.Equal(0, m.A);
    }

    [Fact]
    public void NeedsShortAndMiddleEfforts()
    {
        Assert.Null(PowerModel.Fit(Curve(260, 20000, 1100, 20).Where(p => p.Seconds >= 60).ToList()));
        Assert.Null(PowerModel.Fit(Curve(260, 20000, 1100, 20).Where(p => p.Seconds <= 60).ToList()));
    }
}
