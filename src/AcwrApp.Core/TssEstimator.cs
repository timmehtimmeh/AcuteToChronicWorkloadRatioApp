namespace AcwrApp.Core;

/// <summary>
/// Works out TSS from power for workouts that came without one (or with 0), using the standard formula:
/// TSS = hours × IF² × 100, where IF = normalized power ÷ FTP. When only average power is known it's used in
/// place of NP, which reads a little low for variable efforts like track sessions.
/// </summary>
public static class TssEstimator
{
    /// <summary>Ignore FTPs outside this range as typos.</summary>
    public const int MinFtp = 50, MaxFtp = 700;

    public static bool IsValidFtp(int? ftp) => ftp is >= MinFtp and <= MaxFtp;

    /// <summary>The estimate for one workout, or null when it has no power data or the FTP isn't usable.</summary>
    public static double? Estimate(Workout w, int? ftp, out string basis)
    {
        basis = "";
        if (!IsValidFtp(ftp) || w.DurationSeconds <= 0) return null;
        var (power, label) = w.NormalizedPower is { } np ? (np, "NP") : w.AveragePower is { } ap ? (ap, "avg power") : (0.0, "");
        if (power <= 0) return null;

        double intensity = power / ftp!.Value;
        basis = $"{label} {power:0} W at FTP {ftp} W (IF {intensity:0.00})";
        return w.DurationSeconds / 3600.0 * intensity * intensity * 100;
    }

    /// <summary>Fills in <see cref="Workout.EstimatedTss"/> for every workout without its own TSS; clears it on the rest.</summary>
    public static int Apply(IEnumerable<Workout> workouts, int? ftp)
    {
        int count = 0;
        foreach (var w in workouts)
        {
            if (w.Tss is null && Estimate(w, ftp, out var basis) is { } tss)
            {
                w.EstimatedTss = tss;
                w.EstimatedTssBasis = basis;
                count++;
            }
            else
            {
                w.EstimatedTss = null;
                w.EstimatedTssBasis = "";
            }
        }
        return count;
    }

    /// <summary>
    /// Normalized power from timestamped power samples: resampled to 1 Hz (short dropouts of up to 5 s hold the
    /// last value; longer gaps, such as pauses, are left out), then a 30-second rolling average, raised to the 4th
    /// power, averaged, and the 4th root taken. Null when there's less than a minute of data.
    /// </summary>
    public static double? NormalizedPower(IReadOnlyList<(DateTime Time, double Watts)> samples)
    {
        if (samples.Count < 2) return null;
        var ordered = samples.OrderBy(s => s.Time).ToList();

        var perSecond = new List<double>();
        for (int i = 0; i < ordered.Count; i++)
        {
            perSecond.Add(Math.Max(0, ordered[i].Watts));
            if (i + 1 >= ordered.Count) break;
            int gap = (int)Math.Round((ordered[i + 1].Time - ordered[i].Time).TotalSeconds);
            if (gap >= 2 && gap <= 5)
                for (int k = 1; k < gap; k++) perSecond.Add(Math.Max(0, ordered[i].Watts));
        }
        if (perSecond.Count < 60) return null;

        double window = 0, sum4 = 0;
        int n = 0;
        for (int i = 0; i < perSecond.Count; i++)
        {
            window += perSecond[i];
            if (i >= 30) window -= perSecond[i - 30];
            if (i < 29) continue;
            double avg = window / 30;
            sum4 += avg * avg * avg * avg;
            n++;
        }
        return n == 0 ? null : Math.Pow(sum4 / n, 0.25);
    }
}
