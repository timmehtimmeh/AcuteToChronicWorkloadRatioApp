using AcwrApp.Core;
using ReactiveUI;

namespace AcwrApp.ViewModels;

public sealed partial class MainWindowViewModel
{
    private Dictionary<DateOnly, AcwrDay> _projRpe = new(), _projTss = new();
    private DateOnly _projectionEnd;
    private IReadOnlyList<AcwrDay> _projectedRpeSeries = Array.Empty<AcwrDay>();
    private IReadOnlyList<AcwrDay> _projectedTssSeries = Array.Empty<AcwrDay>();

    // ---- What the Plan tab needs ----

    internal IReadOnlyCollection<Workout> AllWorkouts => _store.All;
    internal DateOnly TodayDate => _today();
    internal AcwrOptions Options => _settings.ToOptions();
    internal Core.AppSettings Settings => _settings;

    public double? SidePanelShare => _settings.SidePanelShare;
    public double? ChartShare => _settings.ChartShare;

    /// <summary>Remembers the panel sizes you dragged to (null puts one back to the default).</summary>
    public void SavePanelShares(double? side, double? chart)
    {
        _settings.SidePanelShare = side;
        _settings.ChartShare = chart;
        SaveSettings();
    }

    internal void SaveSettings()
    {
        if (_settingsPath != null) _settings.Save(_settingsPath);
    }

    /// <summary>Puts planned rides on the calendar (they never count towards the ratio).</summary>
    internal void AddPlanned(IEnumerable<Workout> plans)
    {
        var list = plans.ToList();
        if (list.Count == 0) return;
        foreach (var p in list) _store.Add(p);
        SaveNow();
        RefreshAllDays();
        Recompute();
        Select(_selectedDate);
        StatusText = list.Count == 1
            ? $"Planned {list[0].Name} on {list[0].Date:ddd, MMM d}."
            : $"Added {list.Count} planned days to the calendar.";
        var risky = list.Where(p => !p.IsRestDay && _risks.ContainsKey(p.Date)).ToList();
        if (risky.Count > 0)
            StatusText += $" ⚠ {string.Join(", ", risky.Select(p => $"{p.Name} on {p.Date:ddd MMM d}"))} would push your ratio above 1.3; " +
                          "open the day to see a safer option.";
        Checkpoint(list.Count == 1 ? $"plan {list[0].Name} on {list[0].Date:ddd MMM d}" : $"add {list.Count} planned days");
    }

    // ---- Planned rides that would push the ratio red ----

    private Dictionary<DateOnly, PlanRisk> _risks = new();

    private void UpdateRisks(AcwrOptions opt)
    {
        var risks = PlanRules.Risks(_store.All, _today(), opt);
        bool changed = risks.Count != _risks.Count || risks.Any(r => !_risks.TryGetValue(r.Key, out var old) || old != r.Value);
        _risks = risks;
        if (changed) foreach (var c in _cells) FillCell(c);
        foreach (var vm in SelectedWorkouts.Where(v => v.IsPlanned)) ApplyRisk(vm);
    }

    /// <summary>Puts (or clears) the "reconsider this ride" warning on a planned ride's card.</summary>
    private void ApplyRisk(WorkoutViewModel vm)
    {
        var plan = vm.Model;
        if (plan.IsRestDay || _store.StatusOf(plan, _today()) != PlanStatus.Upcoming || !_risks.TryGetValue(plan.Date, out var risk))
        {
            vm.SetWarning("", null, null);
            return;
        }
        var check = RideCheck.Check(_store.All, _today(), plan.Date, plan.EffectiveTss, plan.Rpe,
            plan.DurationSeconds > 0 ? plan.DurationMinutes : null, Options);
        var max = check.Metrics.Where(m => m.Evaluated)
            .Select(m => m.Metric == LoadMetric.Tss ? $"{m.MaxLoad:0} TSS" : $"{m.MaxLoad:0} session-RPE load");
        var text = $"⚠ Reconsider this ride: it would push your {risk.Describe()} above 1.3." +
                   (max.Any() ? $" The most that day is about {string.Join(" / ", max)}." : "") +
                   (check.Alternative is { IsRest: false } a ? $" Something like {a.Label} ({a.Targets}) keeps you green."
                    : check.Alternative is { IsRest: true } ? " A rest day is the safest choice." : "");
        vm.SetWarning(text, check.Alternative, SwapPlan);
    }

    /// <summary>Replaces a planned ride with the suggested one (undoable).</summary>
    private void SwapPlan(Workout plan, RideOption replacement)
    {
        _store.Remove(plan);
        var w = replacement.ToPlannedWorkout(plan.Date);
        _store.Add(w);
        SaveNow();
        RefreshAllDays();
        Recompute();
        Select(_selectedDate);
        StatusText = $"Swapped {plan.Name} for {w.Name} on {plan.Date:ddd, MMM d}.";
        Checkpoint($"swap {plan.Name} for {w.Name}");
    }

    internal int UpcomingPlanCount => _store.UpcomingPlans(_today()).Count();

    /// <summary>Removes every planned ride and rest day from today on that hasn't been done yet.</summary>
    internal int ClearUpcomingPlans()
    {
        int removed = _store.ClearUpcomingPlans(_today());
        if (removed == 0) return 0;
        SaveNow();
        RefreshAllDays();
        Recompute();
        Select(_selectedDate);
        RefreshReminderBar();
        StatusText = removed == 1 ? "Removed 1 planned day." : $"Removed {removed} planned days.";
        Checkpoint("clear planned rides");
        return removed;
    }

    // ---- Projection ----

    /// <summary>Projected session-RPE ratio from tomorrow on, assuming the planned rides happen (chart: dashed).</summary>
    public IReadOnlyList<AcwrDay> ProjectedRpeSeries { get => _projectedRpeSeries; private set => RaiseAndSet(ref _projectedRpeSeries, value, nameof(ProjectedRpeSeries)); }
    public IReadOnlyList<AcwrDay> ProjectedTssSeries { get => _projectedTssSeries; private set => RaiseAndSet(ref _projectedTssSeries, value, nameof(ProjectedTssSeries)); }

    private void RaiseAndSet<T>(ref T field, T value, string name)
    {
        field = value;
        this.RaisePropertyChanged(name);
    }

    private void ComputeProjection(AcwrOptions opt, List<Workout> live)
    {
        var today = _today();
        var pending = PlanRules.Pending(_store.All, today).ToList();
        if (pending.Count == 0)
        {
            _projRpe = new();
            _projTss = new();
            _projectionEnd = today;
            ProjectedRpeSeries = Array.Empty<AcwrDay>();
            ProjectedTssSeries = Array.Empty<AcwrDay>();
            return;
        }

        _projectionEnd = pending.Max(p => p.Date);
        var rpe = AcwrCalculator.Compute(live, LoadMetric.SessionRpe, opt, _projectionEnd, pending);
        var tss = AcwrCalculator.Compute(live, LoadMetric.Tss, opt, _projectionEnd, pending);
        // Start the dashed line at today so it joins the solid one.
        ProjectedRpeSeries = rpe.Where(d => d.Date >= today).ToList();
        ProjectedTssSeries = tss.Where(d => d.Date >= today).ToList();
        _projRpe = rpe.Where(d => d.Date > today).ToDictionary(d => d.Date);
        _projTss = tss.Where(d => d.Date > today).ToDictionary(d => d.Date);
    }
}
