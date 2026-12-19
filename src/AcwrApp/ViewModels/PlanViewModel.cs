using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive;
using AcwrApp.Core;
using Avalonia.Media;
using ReactiveUI;

namespace AcwrApp.ViewModels;

/// <summary>A projected ratio shown as a small coloured pill.</summary>
public sealed record RatioPill(string Text, IBrush Brush)
{
    public static RatioPill For(string label, double? ratio) =>
        new($"{label} {Format.Ratio(ratio)}", Palette.For(AcwrCalculator.Classify(ratio)));
}

/// <summary>One day of a suggested plan.</summary>
public sealed class PlanDayViewModel : ReactiveObject
{
    private bool _isAdded;

    public PlanDayViewModel(PlanDay day, DateOnly today, Action<PlanDayViewModel> add)
    {
        Day = day;
        DateText = day.Date == today ? "Today"
            : day.Date == today.AddDays(1) ? "Tomorrow"
            : day.Date.ToString("ddd, MMM d", CultureInfo.CurrentCulture);
        if (day.Suggestion is { } s)
        {
            Title = s.Label;
            Targets = s.Targets;
            Description = s.Description;
        }
        else
        {
            var names = day.AlreadyPlanned.Count > 0 ? string.Join(", ", day.AlreadyPlanned.Select(p => p.Name)) : "a recorded workout";
            Title = $"Keeping {names}";
            var tss = day.AlreadyPlanned.Sum(p => p.EffectiveTss ?? 0);
            var rpe = day.AlreadyPlanned.Select(p => p.EffectiveRpe).Where(r => r is not null).DefaultIfEmpty(null).Max();
            Targets = day.AlreadyPlanned.All(p => p.IsRestDay) ? "No riding"
                : $"≈{tss:0} TSS" + (rpe is { } r ? $" · RPE {r}" : "");
            Description = "";
            _isAdded = true;
        }
        var pills = new List<RatioPill>();
        if (day.RpeRatio is not null) pills.Add(RatioPill.For("RPE", day.RpeRatio));
        if (day.TssRatio is not null) pills.Add(RatioPill.For("TSS", day.TssRatio));
        Pills = pills;
        AddCommand = ReactiveCommand.Create(() => add(this));
    }

    public PlanDay Day { get; }
    public string DateText { get; }
    public string Title { get; }
    public string Targets { get; }
    public string Description { get; }
    public bool HasDescription => Description.Length > 0;
    public IReadOnlyList<RatioPill> Pills { get; }
    public ReactiveCommand<Unit, Unit> AddCommand { get; }

    public bool IsAdded
    {
        get => _isAdded;
        set { this.RaiseAndSetIfChanged(ref _isAdded, value); this.RaisePropertyChanged(nameof(CanAdd)); }
    }

    public bool CanAdd => !IsAdded && Day.Suggestion is not null;
}

/// <summary>
/// The Plan tab: suggests rides for the next few days that keep both ratios green, and answers "can I do this ride
/// on that day?" with go / no-go and an alternative.
/// </summary>
public sealed class PlanViewModel : ReactiveObject
{
    private readonly MainWindowViewModel _host;
    private int _startIndex = 1;
    private decimal? _days;
    private decimal? _target;
    private decimal? _restDays;
    private string _notes = "";

    private int _checkDayIndex = 1;
    private string _checkTssText = "";
    private decimal? _checkRpe;
    private decimal? _checkMinutes;
    private RideCheckResult? _result;
    private DateOnly _checkedDate;

    public PlanViewModel(MainWindowViewModel host)
    {
        _host = host;
        _days = host.Settings.PlanDays;
        _target = (decimal)host.Settings.PlanTarget;
        _restDays = host.Settings.PlanRestDays;
        ToggleSuggestCommand = ReactiveCommand.Create(() => { IsSuggestExpanded = !IsSuggestExpanded; });
        ToggleCheckCommand = ReactiveCommand.Create(() => { IsCheckExpanded = !IsCheckExpanded; });
        SuggestCommand = ReactiveCommand.Create(Suggest);
        var hasPlans = this.WhenAnyValue(x => x.UpcomingCount, n => n > 0);
        ClearCommand = ReactiveCommand.Create(() => { ConfirmingClear = true; }, hasPlans);
        CancelClearCommand = ReactiveCommand.Create(() => { ConfirmingClear = false; });
        ConfirmClearCommand = ReactiveCommand.Create(() =>
        {
            ConfirmingClear = false;
            _host.ClearUpcomingPlans();
            if (HasSuggestion) Suggest(); // the old suggestions said "On calendar"; refresh them
        });
        RefreshUpcoming();
        AddAllCommand = ReactiveCommand.Create(AddAll);
        CheckCommand = ReactiveCommand.Create(Check);
        AddCheckedCommand = ReactiveCommand.Create(AddChecked);
        AddAlternativeCommand = ReactiveCommand.Create(AddAlternative);
    }

    // ---- Clearing planned rides ----

    private int _upcomingCount;
    private bool _confirmingClear;

    /// <summary>Planned days from today on that haven't happened yet.</summary>
    public int UpcomingCount
    {
        get => _upcomingCount;
        private set
        {
            this.RaiseAndSetIfChanged(ref _upcomingCount, value);
            this.RaisePropertyChanged(nameof(UpcomingText));
            this.RaisePropertyChanged(nameof(ConfirmClearText));
        }
    }

    public string UpcomingText => UpcomingCount switch
    {
        0 => "No planned rides coming up.",
        1 => "1 planned day coming up.",
        _ => $"{UpcomingCount} planned days coming up.",
    };

    public bool ConfirmingClear
    {
        get => _confirmingClear;
        private set { this.RaiseAndSetIfChanged(ref _confirmingClear, value); this.RaisePropertyChanged(nameof(NotConfirmingClear)); }
    }

    public bool NotConfirmingClear => !ConfirmingClear;

    public string ConfirmClearText =>
        $"Remove {(UpcomingCount == 1 ? "the planned day" : $"all {UpcomingCount} planned days")} from today on? Past plans and anything you've recorded stay.";

    public ReactiveCommand<Unit, Unit> ClearCommand { get; }
    public ReactiveCommand<Unit, Unit> ConfirmClearCommand { get; }
    public ReactiveCommand<Unit, Unit> CancelClearCommand { get; }

    internal void RefreshUpcoming()
    {
        UpcomingCount = _host.UpcomingPlanCount;
        if (UpcomingCount == 0) ConfirmingClear = false;
    }

    // ---- Collapsing (both sections start collapsed) ----

    private bool _isSuggestExpanded;
    private bool _isCheckExpanded;

    public bool IsSuggestExpanded
    {
        get => _isSuggestExpanded;
        set { this.RaiseAndSetIfChanged(ref _isSuggestExpanded, value); this.RaisePropertyChanged(nameof(SuggestChevron)); }
    }

    public bool IsCheckExpanded
    {
        get => _isCheckExpanded;
        set { this.RaiseAndSetIfChanged(ref _isCheckExpanded, value); this.RaisePropertyChanged(nameof(CheckChevron)); }
    }

    public string SuggestChevron => IsSuggestExpanded ? "▾" : "▸";
    public string CheckChevron => IsCheckExpanded ? "▾" : "▸";
    public ReactiveCommand<Unit, Unit> ToggleSuggestCommand { get; }
    public ReactiveCommand<Unit, Unit> ToggleCheckCommand { get; }

    // ---- Suggest a plan ----

    public IReadOnlyList<string> StartOptions { get; } = new[] { "Today", "Tomorrow" };
    public int StartIndex { get => _startIndex; set => this.RaiseAndSetIfChanged(ref _startIndex, value); }

    public decimal? Days
    {
        get => _days;
        set
        {
            this.RaiseAndSetIfChanged(ref _days, value);
            if (value is { } v) { _host.Settings.PlanDays = (int)v; _host.SaveSettings(); }
        }
    }

    /// <summary>Exactly this many rest days in the plan; empty means "let the planner decide".</summary>
    public decimal? RestDays
    {
        get => _restDays;
        set
        {
            this.RaiseAndSetIfChanged(ref _restDays, value);
            _host.Settings.PlanRestDays = value is { } v ? (int)v : null;
            _host.SaveSettings();
        }
    }

    /// <summary>Where to aim inside the green zone.</summary>
    public decimal? Target
    {
        get => _target;
        set
        {
            this.RaiseAndSetIfChanged(ref _target, value);
            if (value is { } v) { _host.Settings.PlanTarget = (double)v; _host.SaveSettings(); }
        }
    }

    public ObservableCollection<PlanDayViewModel> SuggestedDays { get; } = new();
    public bool HasSuggestion => SuggestedDays.Count > 0;
    public bool CanAddAll => SuggestedDays.Any(d => d.CanAdd);

    public string Notes { get => _notes; private set { this.RaiseAndSetIfChanged(ref _notes, value); this.RaisePropertyChanged(nameof(HasNotes)); } }
    public bool HasNotes => Notes.Length > 0;

    public ReactiveCommand<Unit, Unit> SuggestCommand { get; }
    public ReactiveCommand<Unit, Unit> AddAllCommand { get; }

    public void Suggest()
    {
        var today = _host.TodayDate;
        var start = StartIndex == 0 ? today : today.AddDays(1);
        var request = new PlanRequest(start, (int)(Days ?? 3), (double)(Target ?? 1.1m), RestDays is { } r ? (int)r : null);
        var plan = RidePlanner.Suggest(_host.AllWorkouts, today, request, _host.Options);

        SuggestedDays.Clear();
        foreach (var d in plan.Days) SuggestedDays.Add(new PlanDayViewModel(d, today, AddDay));
        Notes = string.Join("\n", plan.Notes);
        this.RaisePropertyChanged(nameof(HasSuggestion));
        this.RaisePropertyChanged(nameof(CanAddAll));
    }

    private void AddDay(PlanDayViewModel d)
    {
        if (!d.CanAdd) return;
        _host.AddPlanned(new[] { d.Day.Suggestion!.ToPlannedWorkout(d.Day.Date) });
        d.IsAdded = true;
        this.RaisePropertyChanged(nameof(CanAddAll));
    }

    private void AddAll()
    {
        var toAdd = SuggestedDays.Where(d => d.CanAdd).ToList();
        _host.AddPlanned(toAdd.Select(d => d.Day.Suggestion!.ToPlannedWorkout(d.Day.Date)));
        foreach (var d in toAdd) d.IsAdded = true;
        this.RaisePropertyChanged(nameof(CanAddAll));
    }

    // ---- Go / no-go ----

    /// <summary>Today and the next week.</summary>
    public IReadOnlyList<string> CheckDayOptions
    {
        get
        {
            var today = _host.TodayDate;
            return Enumerable.Range(0, 8).Select(i => i switch
            {
                0 => "Today",
                1 => "Tomorrow",
                _ => today.AddDays(i).ToString("ddd, MMM d", CultureInfo.CurrentCulture),
            }).ToList();
        }
    }

    public int CheckDayIndex
    {
        get => _checkDayIndex;
        set { this.RaiseAndSetIfChanged(ref _checkDayIndex, value); RefreshAllowance(); }
    }
    public string CheckTssText { get => _checkTssText; set => this.RaiseAndSetIfChanged(ref _checkTssText, value); }
    public decimal? CheckRpe { get => _checkRpe; set { this.RaiseAndSetIfChanged(ref _checkRpe, value); this.RaisePropertyChanged(nameof(AllowanceForInputs)); } }
    public decimal? CheckMinutes { get => _checkMinutes; set { this.RaiseAndSetIfChanged(ref _checkMinutes, value); this.RaisePropertyChanged(nameof(AllowanceForInputs)); } }

    // ---- What the day has room for, before anything is entered ----

    private DayAllowance? _allowance;

    /// <summary>Works out the chosen day's room again (the day changed, or the ratios were recalculated).</summary>
    public void RefreshAllowance()
    {
        var today = _host.TodayDate;
        _allowance = RideCheck.Allowance(_host.AllWorkouts, today, today.AddDays(Math.Clamp(CheckDayIndex, 0, 7)), _host.Options);
        foreach (var n in new[] { nameof(HasAllowance), nameof(AllowanceTitle), nameof(AllowanceLines), nameof(AllowanceForInputs) })
            this.RaisePropertyChanged(n);
    }

    private DayAllowance Room
    {
        get
        {
            if (_allowance is null)
            {
                var today = _host.TodayDate;
                _allowance = RideCheck.Allowance(_host.AllWorkouts, today, today.AddDays(Math.Clamp(CheckDayIndex, 0, 7)), _host.Options);
            }
            return _allowance;
        }
    }

    public bool HasAllowance => Room.HasAny;

    public string AllowanceTitle
    {
        get
        {
            var a = Room;
            string day = CheckDayIndex switch { 0 => "today", 1 => "tomorrow", _ => a.Date.ToString("dddd, MMM d", CultureInfo.CurrentCulture) };
            if (a.RestOnly) return $"Rest {day}: anything more takes a ratio above 1.3.";
            if (a.GreenOutOfReach) return $"No ride {day} gets both ratios into the green; this keeps them at or under 1.3:";
            return $"To stay in the green {day}:";
        }
    }

    /// <summary>"Up to 112 TSS (at least 40 to stay above 0.8)", the session-RPE limit with examples, and whether a
    /// rest day keeps you green.</summary>
    public IReadOnlyList<string> AllowanceLines
    {
        get
        {
            var a = Room;
            var lines = new List<string>();
            if (a.RestOnly) return lines;
            bool green = !a.GreenOutOfReach;
            if (a.TssMax is { } tMax)
            {
                var line = $"Up to {Math.Floor(tMax):0} TSS";
                if (green && a.TssMin is > 0.5 and var tMin) line += $" (at least {Math.Ceiling(tMin):0} to get above 0.8)";
                lines.Add(line + ".");
            }
            if (a.SrpeMax is { } sMax)
            {
                var line = $"Up to {Math.Floor(sMax):0} session-RPE load (RPE × minutes)";
                if (green && a.SrpeMin is > 0.5 and var sMin) line += $", at least {Math.Ceiling(sMin):0}";
                var examples = new[] { 4, 6, 8 }.Select(r => (Rpe: r, Minutes: sMax / r)).Where(e => e.Minutes >= 10)
                    .Select(e => $"{FormatMinutes(e.Minutes)} at RPE {e.Rpe}").ToList();
                lines.Add(line + (examples.Count > 0 ? $": about {string.Join(", ", examples)}." : "."));
            }
            if (a.RestIsGreen) lines.Add("A rest day keeps you green too.");
            else if (a.TssRatioIfRest < AcwrCalculator.LowBelow || a.SrpeRatioIfRest < AcwrCalculator.LowBelow)
                lines.Add("A rest day would leave you under 0.8 (on the easy side).");
            return lines;
        }
    }

    /// <summary>With a duration or an RPE typed in: the highest RPE for that duration, or the longest ride at that RPE.</summary>
    public string AllowanceForInputs
    {
        get
        {
            var a = Room;
            if (a.SrpeMax is not { } sMax || a.RestOnly) return "";
            if (CheckMinutes is { } m && m > 0 && CheckRpe is null)
            {
                double rpe = sMax / (double)m;
                return rpe >= 10 ? $"At {FormatMinutes((double)m)}, any RPE stays at or under 1.3."
                    : rpe < 1 ? $"At {FormatMinutes((double)m)}, even RPE 1 is too much."
                    : $"At {FormatMinutes((double)m)}: up to RPE {Math.Floor(rpe):0}.";
            }
            if (CheckRpe is { } r && r > 0 && CheckMinutes is null)
                return $"At RPE {r:0}: up to {FormatMinutes(sMax / (double)r)}.";
            return "";
        }
    }

    private static string FormatMinutes(double minutes)
    {
        int mins = (int)Math.Floor(minutes);
        return mins >= 60 ? $"{mins / 60}:{mins % 60:00}" : $"{mins} min";
    }

    public ReactiveCommand<Unit, Unit> CheckCommand { get; }
    public ReactiveCommand<Unit, Unit> AddCheckedCommand { get; }
    public ReactiveCommand<Unit, Unit> AddAlternativeCommand { get; }

    public bool HasResult => _result is not null;
    public string VerdictText => _result?.Verdict switch
    {
        CheckVerdict.Go => "GO",
        CheckVerdict.GoEasy => "GO (on the easy side)",
        CheckVerdict.NoGo => "NO GO",
        CheckVerdict.NotEnoughData => "Can't tell yet",
        _ => "",
    };

    public IBrush VerdictBrush => _result?.Verdict switch
    {
        CheckVerdict.Go => Palette.ZoneOptimal,
        CheckVerdict.GoEasy => Palette.ZoneLow,
        CheckVerdict.NoGo => Palette.ZoneVeryHigh,
        _ => Palette.Muted,
    };

    public string Summary => _result?.Summary ?? "";

    /// <summary>A stop sign next to NO GO; a traffic light on green next to GO.</summary>
    public bool ShowStopSign => _result?.Verdict == CheckVerdict.NoGo;
    public bool ShowGreenLight => _result?.Verdict is CheckVerdict.Go or CheckVerdict.GoEasy;

    /// <summary>"TSS 140 → ratio 1.42 (most that day: 118)".</summary>
    public IReadOnlyList<string> MetricLines => _result?.Metrics.Where(m => m.Evaluated).Select(m =>
    {
        var k = _result.RpePerTss;
        var ratio = Format.Ratio(m.Ratio);
        // An estimated load says how it was estimated, and its limit is also given in the units you entered.
        if (m.LoadEstimated && k is { } perTss && m.Metric == LoadMetric.SessionRpe)
            return $"Session RPE load ≈{m.Load:0} (your rides average {perTss:0.0} per TSS point) → ratio {ratio}. " +
                   $"Most that day: {Math.Floor(m.MaxLoad):0} (≈{Math.Floor(m.MaxLoad / perTss):0} TSS).";
        if (m.LoadEstimated && k is { } perTss2 && m.Metric == LoadMetric.Tss)
            return $"TSS ≈{m.Load:0} (your rides average {perTss2:0.0} session-RPE load per TSS point) → ratio {ratio}. " +
                   $"Most that day: {m.MaxLoad:0} TSS.";
        var name = m.Metric == LoadMetric.Tss ? "TSS" : "Session RPE load";
        return $"{name} {m.Load:0} → ratio {ratio}. Most that day: {m.MaxLoad:0}.";
    }).ToList() ?? new List<string>();

    public bool HasAlternative => _result?.Alternative is not null;
    public string AlternativeTitle => _result?.Alternative is { } a ? $"Try instead: {a.Label}" : "";
    public string AlternativeTargets => _result?.Alternative is { } a ? $"{a.Targets}. {a.Description}" : "";
    public IReadOnlyList<RatioPill> AlternativePills
    {
        get
        {
            var list = new List<RatioPill>();
            if (_result?.AlternativeRpeRatio is not null) list.Add(RatioPill.For("RPE", _result.AlternativeRpeRatio));
            if (_result?.AlternativeTssRatio is not null) list.Add(RatioPill.For("TSS", _result.AlternativeTssRatio));
            return list;
        }
    }

    public bool CanAddChecked => _result?.Verdict is CheckVerdict.Go or CheckVerdict.GoEasy;

    /// <summary>What the last check was for, so it can be run again when the numbers behind it change.</summary>
    private (int DayIndex, double? Tss, int? Rpe, double? Minutes)? _lastCheck;

    public void Check()
    {
        double? tss = double.TryParse(CheckTssText, NumberStyles.Float, CultureInfo.CurrentCulture, out var t) && t >= 0 ? t : null;
        _lastCheck = (Math.Clamp(CheckDayIndex, 0, 7), tss, CheckRpe is { } r ? (int)r : null, CheckMinutes is { } m ? (double)m : null);
        RunCheck();
    }

    /// <summary>
    /// Runs the last check again (same ride, same day) against the current numbers: called whenever the ratios are
    /// recalculated, e.g. after switching between EWMA and rolling averages, changing the windows, or a sync.
    /// </summary>
    public void RefreshCheck()
    {
        if (_allowance != null) RefreshAllowance();
        if (_lastCheck != null && _result != null) RunCheck();
    }

    private void RunCheck()
    {
        if (_lastCheck is not { } c) return;
        var today = _host.TodayDate;
        _checkedDate = today.AddDays(c.DayIndex);
        _result = RideCheck.Check(_host.AllWorkouts, today, _checkedDate, c.Tss, c.Rpe, c.Minutes, _host.Options);
        RaiseResult();
    }

    private void AddChecked()
    {
        if (_result == null) return;
        var tssMetric = _result.Metrics.First(x => x.Metric == LoadMetric.Tss);
        int minutes = (int)(CheckMinutes ?? 60);
        _host.AddPlanned(new[]
        {
            new Workout
            {
                Source = WorkoutSource.Planned,
                StartLocal = _checkedDate.ToDateTime(new TimeOnly(8, 0)),
                Name = "Planned ride",
                TypeKey = "road_biking",
                DurationSeconds = minutes * 60,
                Rpe = CheckRpe is { } r ? (int)r : null,
                TssOverride = tssMetric.Load > 0 ? Math.Round(tssMetric.Load) : null,
            },
        });
    }

    private void AddAlternative()
    {
        if (_result?.Alternative is not { } alt) return;
        _host.AddPlanned(new[] { alt.ToPlannedWorkout(_checkedDate) });
    }

    private void RaiseResult()
    {
        foreach (var name in new[] { nameof(HasResult), nameof(VerdictText), nameof(VerdictBrush), nameof(Summary), nameof(MetricLines),
                     nameof(ShowStopSign), nameof(ShowGreenLight),
                     nameof(HasAlternative), nameof(AlternativeTitle), nameof(AlternativeTargets), nameof(AlternativePills), nameof(CanAddChecked) })
            this.RaisePropertyChanged(name);
    }
}
