namespace AcwrApp.Core;

/// <param name="Start">First day to plan.</param>
/// <param name="Days">How many days to plan (1–14).</param>
/// <param name="TargetRatio">Where in the green zone to aim (up to 1.3, its top). 1.0 holds fitness steady; up to ~1.2 builds it.</param>
/// <param name="RestDays">
/// Exactly how many rest days the plan should have (rest days you've already planned count), placed where they keep
/// the ratios greenest. Null lets the planner decide (at least one day off a week).
/// </param>
public sealed record PlanRequest(DateOnly Start, int Days, double TargetRatio = 1.1, int? RestDays = null);

/// <summary>One day of a suggested plan.</summary>
/// <param name="Suggestion">The suggested ride (or rest), or null when the day already has something planned or done.</param>
/// <param name="AlreadyPlanned">What's already on the day; kept as it is.</param>
/// <param name="RpeRatio">Projected session-RPE ratio on that day, if you follow the plan.</param>
/// <param name="TssRatio">Projected TSS ratio on that day.</param>
public sealed record PlanDay(
    DateOnly Date,
    RideOption? Suggestion,
    IReadOnlyList<Workout> AlreadyPlanned,
    double? RpeRatio,
    double? TssRatio);

public sealed record PlanSuggestion(IReadOnlyList<PlanDay> Days, IReadOnlyList<string> Notes);

/// <summary>
/// Suggests a ride or a rest day for each of the next few days so the projected session-RPE and TSS ratios stay in
/// the green zone (0.8–1.3), aiming at the target ratio. Days that already have a planned ride keep it. Uses a beam
/// search over the ride catalog, plus a few training-sense rules: no more than two hard days in a row, no more than
/// three hard days in any week, and at least one rest day a week.
/// </summary>
public static class RidePlanner
{
    public const int BeamWidth = 60;

    /// <summary>With a set number of rest days, the beam keeps this many states per rest-day count so every count survives.</summary>
    public const int BucketWidth = 30;

    private sealed class State
    {
        public required LoadProjector Rpe;
        public required LoadProjector Tss;
        public required List<RideOption?> Picks;
        public required List<(double? Rpe, double? Tss)> Ratios;
        public double Score;
        public int HardStreak;
        public int DaysSinceRest;
        public int Rests;
        public required List<bool> RecentHard; // hard-day flags for the last 7 days, newest last
        public RideOption? Last;
    }

    public static PlanSuggestion Suggest(IReadOnlyCollection<Workout> all, DateOnly today, PlanRequest request, AcwrOptions options)
    {
        var opt = options.Validated();
        int days = Math.Clamp(request.Days, 1, 14);
        var start = request.Start < today ? today : request.Start;
        var baseline = Baseline.Build(all, today, start.AddDays(-1), opt);
        var notes = new List<string>();

        bool useRpe = baseline.HasRpe, useTss = baseline.HasTss;
        if (!useRpe && !useTss)
        {
            notes.Add("There's no training load history yet, so there's nothing to keep the ratio relative to. " +
                      "Sync or import a few weeks of workouts first.");
        }
        else
        {
            if (!useRpe) notes.Add("No session-RPE history yet, so only the TSS ratio was used. Enter RPE on your workouts to plan with both.");
            if (!useTss) notes.Add("No TSS history yet, so only the session-RPE ratio was used.");
            if (baseline.Rpe.Days < opt.ChronicDays && baseline.Tss.Days < opt.ChronicDays)
                notes.Add($"Less than {opt.ChronicDays} days of history, so the projected ratios aren't reliable yet.");
        }

        // What the last week looked like, so the rules carry over from your actual training.
        var recentHard = new List<bool>();
        int sinceRest = 0, streak = 0;
        bool restSeen = false;
        for (int back = 7; back >= 1; back--)
        {
            var day = baseline.FixedOn(start.AddDays(-back)).ToList();
            bool hard = day.Any(IsHard);
            recentHard.Add(hard);
            streak = hard ? streak + 1 : 0;
        }
        for (int back = 1; back <= 14 && !restSeen; back++)
        {
            if (baseline.FixedOn(start.AddDays(-back)).Sum(w => w.Load(LoadMetric.SessionRpe) ?? w.Load(LoadMetric.Tss) ?? 0) <= 0)
                restSeen = true;
            else sinceRest++;
        }

        var beam = new List<State>
        {
            new()
            {
                Rpe = baseline.Rpe.Clone(), Tss = baseline.Tss.Clone(), Picks = new(), Ratios = new(),
                HardStreak = streak, DaysSinceRest = sinceRest, RecentHard = recentHard,
            },
        };

        // Rest-day bookkeeping: which days are already decided, and how many rest days are still to place.
        var fixedDays = Enumerable.Range(0, days).Select(d => baseline.FixedOn(start.AddDays(d)).ToList()).ToList();
        bool IsFixedRest(List<Workout> f) => f.Count > 0 && f.All(w => (w.Load(LoadMetric.SessionRpe) ?? 0) <= 0 && (w.Load(LoadMetric.Tss) ?? 0) <= 0);
        var fixedRestAfter = new int[days];
        var openAfter = new int[days];
        for (int d = days - 2; d >= 0; d--)
        {
            fixedRestAfter[d] = fixedRestAfter[d + 1] + (IsFixedRest(fixedDays[d + 1]) ? 1 : 0);
            openAfter[d] = openAfter[d + 1] + (fixedDays[d + 1].Count == 0 ? 1 : 0);
        }
        int fixedRestTotal = fixedDays.Count(IsFixedRest);
        int openTotal = fixedDays.Count(f => f.Count == 0);
        int? restTarget = null;
        if (request.RestDays is { } wanted)
        {
            restTarget = Math.Clamp(wanted, fixedRestTotal, fixedRestTotal + openTotal);
            if (restTarget != wanted)
                notes.Add(restTarget > wanted
                    ? $"You already have {fixedRestTotal} rest day{(fixedRestTotal == 1 ? "" : "s")} planned in these days, so the plan has {restTarget}."
                    : $"Only {fixedRestTotal + openTotal} of these days are free, so the plan has {restTarget} rest days.");
        }

        bool Feasible(int rests, int d) =>
            restTarget is not { } n || (rests + fixedRestAfter[d] <= n && rests + fixedRestAfter[d] + openAfter[d] >= n);

        for (int d = 0; d < days; d++)
        {
            var date = start.AddDays(d);
            var fixedHere = fixedDays[d];
            var next = new List<State>();

            foreach (var s in beam)
            {
                if (fixedHere.Count > 0)
                {
                    double fr = fixedHere.Sum(w => w.Load(LoadMetric.SessionRpe) ?? 0), ft = fixedHere.Sum(w => w.Load(LoadMetric.Tss) ?? 0);
                    bool fixedRest = IsFixedRest(fixedHere);
                    if (!Feasible(s.Rests + (fixedRest ? 1 : 0), d)) continue;
                    next.Add(Advance(s, date, null, fr, ft, fixedHere.Any(IsHard), fixedRest, request.TargetRatio, useRpe, useTss, restTarget is null));
                    continue;
                }
                foreach (var o in RideCatalog.All)
                {
                    if (!Feasible(s.Rests + (o.IsRest ? 1 : 0), d)) continue;
                    next.Add(Advance(s, date, o, o.SessionRpe, o.Tss, o.IsHard, o.IsRest, request.TargetRatio, useRpe, useTss, restTarget is null));
                }
            }

            beam = restTarget is null
                ? next.OrderBy(s => s.Score).Take(BeamWidth).ToList()
                : next.GroupBy(s => s.Rests).SelectMany(g => g.OrderBy(s => s.Score).Take(BucketWidth)).ToList();
        }

        var best = beam.OrderBy(s => s.Score).First();
        var result = new List<PlanDay>();
        for (int d = 0; d < days; d++)
        {
            var date = start.AddDays(d);
            result.Add(new PlanDay(date, best.Picks[d], baseline.FixedOn(date).Where(w => w.IsPlanned).ToList(),
                useRpe ? best.Ratios[d].Rpe : null, useTss ? best.Ratios[d].Tss : null));
        }

        var outside = result.Where(r => IsOutside(r.RpeRatio) || IsOutside(r.TssRatio)).ToList();
        if (outside.Count > 0)
        {
            string Day(PlanDay r)
            {
                var parts = new List<string>();
                if (IsOutside(r.RpeRatio)) parts.Add($"RPE {r.RpeRatio:0.00}");
                if (IsOutside(r.TssRatio)) parts.Add($"TSS {r.TssRatio:0.00}");
                return $"{r.Date:ddd MMM d} ({string.Join(", ", parts)})";
            }
            bool anyPlanned = result.Any(r => r.AlreadyPlanned.Count > 0);
            var reasons = new List<string>();
            if (restTarget is not null) reasons.Add("the rest days you asked for");
            if (anyPlanned) reasons.Add("the rides already planned");
            reasons.Add("the load you're coming from");
            var why = reasons.Count == 1 ? reasons[0] : string.Join(", ", reasons.Take(reasons.Count - 1)) + " and " + reasons[^1];
            notes.Add($"Not every day could be kept in the green zone with {why}: " +
                      $"{string.Join("; ", outside.Select(Day))}. Those days are as close as the planner could get.");
        }
        if (useRpe && useTss && HeldBack(result, request.TargetRatio, all, today, start, opt) is { } held) notes.Add(held);
        return new PlanSuggestion(result, notes);
    }

    /// <summary>
    /// When one ratio is holding the plan back (it's at the target or 1.3 while the other stays well under the
    /// target), says which and, where it can tell, why: workouts with no RPE count as zero session-RPE load (or with
    /// no TSS, as zero TSS), which keeps that ratio's chronic load low.
    /// </summary>
    internal static string? HeldBack(IReadOnlyList<PlanDay> days, double target, IReadOnlyCollection<Workout> all, DateOnly today,
        DateOnly start, AcwrOptions opt)
    {
        var both = days.Where(d => d.RpeRatio is not null && d.TssRatio is not null).ToList();
        if (both.Count == 0) return null;
        double rpe = both.Average(d => d.RpeRatio!.Value), tss = both.Average(d => d.TssRatio!.Value);
        double cap = Math.Min(target, AcwrCalculator.HighAbove);
        bool rpeHolds = rpe > tss;
        double high = Math.Max(rpe, tss), low = Math.Min(rpe, tss);
        if (cap - low < 0.12 || high < cap - 0.1 || high - low < 0.12) return null;

        var (holder, other, metric) = rpeHolds ? ("session-RPE", "TSS", LoadMetric.SessionRpe) : ("TSS", "session-RPE", LoadMetric.Tss);
        double? now = AcwrCalculator.Compute(all, metric, opt, today).LastOrDefault()?.Ratio;
        var text = $"Your {holder} ratio is holding this plan back" +
                   (now is { } n ? $": it's at {n:0.00} now, and" : ":") +
                   $" keeping it at or under {cap:0.0#} leaves your {other} ratio averaging {low:0.00} instead of {target:0.0#}.";
        int missing = AcwrCalculator.MissingInWindow(all, metric, start.AddDays(-1), opt.ChronicDays);
        if (missing > 0)
            text += rpeHolds
                ? $" That's partly because {missing} workout{(missing == 1 ? "" : "s")} in the last {opt.ChronicDays} days {(missing == 1 ? "has" : "have")} no RPE, " +
                  "so they count as zero session-RPE load. Enter their RPE, or turn on Estimate missing RPE from TSS in Settings → Ratio."
                : $" That's partly because {missing} workout{(missing == 1 ? "" : "s")} in the last {opt.ChronicDays} days {(missing == 1 ? "has" : "have")} no TSS, " +
                  "so they count as zero. Set your FTP, turn on TSS from heart rate in Settings → Ratio, or type their TSS in.";
        else
            text += $" Your recent workouts bring a different mix of {holder} and {other} load than the planner's rides, so {holder} reaches the limit first.";
        return text;
    }

    private static bool IsOutside(double? r) => r is < AcwrCalculator.LowBelow or > AcwrCalculator.HighAbove;

    private static bool IsHard(Workout w) => w.EffectiveRpe >= 7;

    private static State Advance(State s, DateOnly date, RideOption? pick, double rpeLoad, double tssLoad, bool hard,
        bool rest, double target, bool useRpe, bool useTss, bool weeklyRestRule)
    {
        var rpe = s.Rpe.Clone();
        var tss = s.Tss.Clone();
        var r1 = rpe.Step(date, rpeLoad).Ratio;
        var r2 = tss.Step(date, tssLoad).Ratio;

        double score = s.Score;
        if (useRpe) score += Penalty(r1, target);
        if (useTss) score += Penalty(r2, target);

        int streak = hard ? s.HardStreak + 1 : 0;
        if (streak >= 3) score += 8;      // three hard days in a row
        else if (streak == 2) score += 2;

        var recent = new List<bool>(s.RecentHard) { hard };
        if (recent.Count > 7) recent.RemoveAt(0);
        int hardThisWeek = recent.Count(h => h);
        if (hard && hardThisWeek > 3) score += 3 * (hardThisWeek - 3);

        int sinceRest = rest ? 0 : s.DaysSinceRest + 1;
        if (weeklyRestRule && sinceRest >= 7) score += 3 + 2 * (sinceRest - 7); // at least one day off a week

        if (pick is not null && s.Last is not null && pick.Name == s.Last.Name && !pick.IsRest) score += 0.3; // a bit of variety

        return new State
        {
            Rpe = rpe,
            Tss = tss,
            Picks = new List<RideOption?>(s.Picks) { pick },
            Ratios = new List<(double?, double?)>(s.Ratios) { (r1, r2) },
            Score = score,
            HardStreak = streak,
            DaysSinceRest = sinceRest,
            Rests = s.Rests + (rest ? 1 : 0),
            RecentHard = recent,
            Last = pick ?? s.Last,
        };
    }

    /// <summary>Leaving the green zone costs far more than missing the target inside it; going high costs more than low.</summary>
    internal static double Penalty(double? ratio, double target)
    {
        if (ratio is not { } r) return 0;
        double p = 4 * (r - target) * (r - target);
        if (r > AcwrCalculator.HighAbove) p += 50 + 200 * (r - AcwrCalculator.HighAbove);
        else if (r < AcwrCalculator.LowBelow) p += 5 + 40 * (AcwrCalculator.LowBelow - r);
        return p;
    }
}
