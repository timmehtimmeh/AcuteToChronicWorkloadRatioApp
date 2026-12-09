namespace AcwrApp.Core;

/// <summary>
/// A smooth power–duration curve fitted to your best efforts: the omni-domain power–duration model (OmPD,
/// Puchowicz et al., 2020). It spans sprints to multi-hour rides with four numbers:
/// <list type="bullet">
/// <item><b>Pmax</b>: peak (sprint) power;</item>
/// <item><b>CP</b>: critical power, what you can sustain for roughly half an hour or so;</item>
/// <item><b>W′</b>: the work you can do above CP before tiring;</item>
/// <item><b>A</b>: how fast power fades past 30 minutes (watts per log-unit of time).</item>
/// </list>
/// P(t) = W′/t · (1 − e^(−t·(Pmax−CP)/W′)) + CP, minus A·ln(t/1800) beyond 30 minutes.
/// </summary>
public sealed record PowerModel(double Cp, double WPrime, double Pmax, double A, double TypicalErrorPercent, int Points)
{
    /// <summary>Beyond this the long-duration fade kicks in (30 minutes, as in OmPD).</summary>
    public const double FadeStart = 1800;

    /// <summary>The model's power for a duration in seconds.</summary>
    public double PowerAt(double seconds) => Evaluate(Cp, WPrime, Pmax, A, seconds);

    private static double Evaluate(double cp, double wPrime, double pmax, double a, double t)
    {
        t = Math.Max(1, t);
        double p = wPrime / t * (1 - Math.Exp(-t * (pmax - cp) / wPrime)) + cp;
        if (t > FadeStart) p -= a * Math.Log(t / FadeStart);
        return p;
    }

    /// <summary>The model at <paramref name="count"/> log-spaced durations from 1 s to <paramref name="maxSeconds"/>, for drawing.</summary>
    public IReadOnlyList<CurvePoint> Sample(int maxSeconds, int count = 120)
    {
        var list = new List<CurvePoint>(count);
        double lnMax = Math.Log(Math.Max(2, maxSeconds));
        for (int i = 0; i < count; i++)
        {
            double t = Math.Exp(lnMax * i / (count - 1));
            list.Add(new CurvePoint((int)Math.Round(t), PowerAt(t)));
        }
        return list;
    }

    /// <summary>
    /// Fits the model to a best-of curve. Needs a short effort (≤ 15 s), something in the 2–20 minute range and at
    /// least five points; returns null otherwise.
    /// </summary>
    /// <remarks>
    /// A best-of curve mixes all-out efforts with durations you never really pushed, which sit below your true
    /// limit. So the fit is weighted towards the top: points above the curve count four times as much as points
    /// below, which makes the curve follow your best efforts instead of averaging them with the soft ones. Errors are
    /// measured as percentages so sprints and long rides count equally. Solved with Nelder–Mead.
    /// </remarks>
    public static PowerModel? Fit(IReadOnlyList<CurvePoint> best)
    {
        var pts = best.Where(p => p.Watts > 0 && p.Seconds >= 1).OrderBy(p => p.Seconds).ToList();
        if (pts.Count < 5 || pts[0].Seconds > 15 || !pts.Any(p => p.Seconds is >= 120 and <= 1200)) return null;
        bool hasLong = pts.Any(p => p.Seconds > FadeStart * 1.2);

        // Starting point: sprint from the short end, CP and W′ from the 2-parameter fit (or rough rules).
        double pmax0 = pts.Where(p => p.Seconds <= 5).Select(p => p.Watts).DefaultIfEmpty(pts[0].Watts).Max();
        var est = FtpEstimator.Estimate(pts);
        double cp0 = est.CriticalPower ?? 0.9 * pts.Where(p => p.Seconds >= 600).Select(p => p.Watts).DefaultIfEmpty(pmax0 * 0.3).Max();
        double w0 = est.WPrime ?? 20000;
        double a0 = hasLong ? 0.1 * cp0 : 0;

        // Parameters in log form keep them positive: ln CP, ln W′, ln(Pmax − CP), ln(A + 1).
        double[] start = { Math.Log(cp0), Math.Log(Math.Max(1000, w0)), Math.Log(Math.Max(10, pmax0 - cp0)), Math.Log(a0 + 1) };

        double Loss(double[] x)
        {
            double cp = Math.Exp(x[0]), w = Math.Exp(x[1]), pmax = cp + Math.Exp(x[2]), a = hasLong ? Math.Exp(x[3]) - 1 : 0;
            if (a < 0 || w > 200_000 || cp > 2000) return double.MaxValue;
            double sum = 0;
            foreach (var p in pts)
            {
                double r = (p.Watts - Evaluate(cp, w, pmax, a, p.Seconds)) / p.Watts;
                sum += (r > 0 ? 4 : 1) * r * r;
            }
            return sum;
        }

        var bestX = NelderMead(Loss, start, hasLong ? 4 : 3);
        double cpF = Math.Exp(bestX[0]), wF = Math.Exp(bestX[1]), pmaxF = cpF + Math.Exp(bestX[2]);
        double aF = hasLong ? Math.Max(0, Math.Exp(bestX[3]) - 1) : 0;

        // Typical (RMS) percentage gap between the curve and your bests.
        double rms = Math.Sqrt(pts.Average(p =>
        {
            double r = (p.Watts - Evaluate(cpF, wF, pmaxF, aF, p.Seconds)) / p.Watts;
            return r * r;
        })) * 100;

        return new PowerModel(cpF, wF, pmaxF, aF, rms, pts.Count);
    }

    /// <summary>Nelder–Mead simplex minimisation over the first <paramref name="dims"/> parameters.</summary>
    private static double[] NelderMead(Func<double[], double> f, double[] start, int dims, int maxIter = 4000)
    {
        int n = dims;
        var simplex = new double[n + 1][];
        var values = new double[n + 1];
        for (int i = 0; i <= n; i++)
        {
            simplex[i] = (double[])start.Clone();
            if (i > 0) simplex[i][i - 1] += 0.3; // 30% step in log space
            values[i] = f(simplex[i]);
        }

        for (int iter = 0; iter < maxIter; iter++)
        {
            Array.Sort(values, simplex);
            if (Math.Abs(values[n] - values[0]) < 1e-12 * (1 + Math.Abs(values[0]))) break;

            var centroid = new double[start.Length];
            Array.Copy(start, centroid, start.Length);
            for (int j = 0; j < n; j++) centroid[j] = 0;
            for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) centroid[j] += simplex[i][j] / n;

            double[] Point(double coef)
            {
                var p = (double[])simplex[n].Clone();
                for (int j = 0; j < n; j++) p[j] = centroid[j] + coef * (simplex[n][j] - centroid[j]);
                return p;
            }

            var reflected = Point(-1);
            double fr = f(reflected);
            if (fr < values[0])
            {
                var expanded = Point(-2);
                double fe = f(expanded);
                if (fe < fr) { simplex[n] = expanded; values[n] = fe; }
                else { simplex[n] = reflected; values[n] = fr; }
            }
            else if (fr < values[n - 1])
            {
                simplex[n] = reflected; values[n] = fr;
            }
            else
            {
                var contracted = Point(fr < values[n] ? -0.5 : 0.5);
                double fc = f(contracted);
                if (fc < Math.Min(fr, values[n])) { simplex[n] = contracted; values[n] = fc; }
                else
                {
                    // Shrink towards the best point.
                    for (int i = 1; i <= n; i++)
                    {
                        for (int j = 0; j < n; j++) simplex[i][j] = simplex[0][j] + 0.5 * (simplex[i][j] - simplex[0][j]);
                        values[i] = f(simplex[i]);
                    }
                }
            }
        }
        Array.Sort(values, simplex);
        return simplex[0];
    }
}
