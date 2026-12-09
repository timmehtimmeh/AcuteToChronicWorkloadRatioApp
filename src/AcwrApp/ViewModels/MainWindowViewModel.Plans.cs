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
        Checkpoint(list.Count == 1 ? $"plan {list[0].Name} on {list[0].Date:ddd MMM d}" : $"add {list.Count} planned days");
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
