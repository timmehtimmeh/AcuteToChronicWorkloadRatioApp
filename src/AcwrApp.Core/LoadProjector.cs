namespace AcwrApp.Core;

/// <summary>
/// Steps the acute and chronic loads forward one day at a time. <see cref="AcwrCalculator"/> uses it for the history,
/// and the planner clones it to try out "what if I rode X tomorrow" without recomputing everything.
/// </summary>
public sealed class LoadProjector
{
    private readonly AcwrOptions _opt;
    private readonly double _la, _lc;
    private double _acute, _chronic;
    private readonly Queue<double> _recent; // last ChronicDays loads, oldest first (rolling averages)
    private int _days;

    private LoadProjector(AcwrOptions opt, double seed, Queue<double> recent, int days)
    {
        _opt = opt;
        _la = 2.0 / (opt.AcuteDays + 1);
        _lc = 2.0 / (opt.ChronicDays + 1);
        _acute = seed;
        _chronic = seed;
        _recent = recent;
        _days = days;
    }

    /// <summary>A projector with no history. <paramref name="ewmaSeed"/> is where both EWMAs start.</summary>
    public static LoadProjector Start(AcwrOptions options, double ewmaSeed) =>
        new(options.Validated(), ewmaSeed, new Queue<double>(), 0);

    /// <summary>
    /// EWMAs start at the mean daily load of the first chronic window instead of zero. Starting at zero makes the
    /// chronic average lag for weeks, which inflates every early ratio.
    /// </summary>
    public static double SeedFor(IReadOnlyList<double> loads, AcwrOptions options)
    {
        var opt = options.Validated();
        int seedDays = Math.Min(opt.ChronicDays, loads.Count);
        double sum = 0;
        for (int i = 0; i < seedDays; i++) sum += loads[i];
        return sum / opt.ChronicDays;
    }

    /// <summary>Days stepped so far.</summary>
    public int Days => _days;

    /// <summary>The chronic load after the last step (by the configured method).</summary>
    public double Chronic { get; private set; }

    public LoadProjector Clone()
    {
        var p = new LoadProjector(_opt, 0, new Queue<double>(_recent), _days) { Chronic = Chronic };
        p._acute = _acute;
        p._chronic = _chronic;
        return p;
    }

    /// <summary>Adds one day's load and returns that day's numbers.</summary>
    public AcwrDay Step(DateOnly date, double load, int missing = 0)
    {
        _days++;
        _recent.Enqueue(load);
        while (_recent.Count > _opt.ChronicDays) _recent.Dequeue();

        double acute, chronic;
        if (_opt.Method == AcwrMethod.Ewma)
        {
            _acute = load * _la + (1 - _la) * _acute;
            _chronic = load * _lc + (1 - _lc) * _chronic;
            acute = _acute;
            chronic = _chronic;
        }
        else
        {
            // Days before the first workout count as zero, which is what a short queue amounts to.
            var arr = _recent.ToArray();
            int a = _opt.AcuteDays, c = _opt.ChronicDays;
            double acuteSum = arr.Skip(Math.Max(0, arr.Length - a)).Sum();
            acute = acuteSum / a;
            chronic = _opt.Uncoupled
                ? arr.Take(Math.Max(0, arr.Length - a)).Sum() / (c - a)
                : arr.Sum() / c;
        }

        Chronic = chronic;
        return new AcwrDay(date, load, acute, chronic, chronic > 1e-9 ? acute / chronic : null, _days >= _opt.ChronicDays, missing);
    }

    /// <summary>The ratio a given load on the next day would produce, without changing this projector.</summary>
    public double? RatioIf(DateOnly date, double load) => Clone().Step(date, load).Ratio;
}
