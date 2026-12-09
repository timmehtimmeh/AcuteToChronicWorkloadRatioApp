using System.Globalization;
using System.Reactive;
using AcwrApp.Core;
using Avalonia.Media;
using ReactiveUI;

namespace AcwrApp.ViewModels;

/// <summary>A compact workout line inside a calendar day.</summary>
public sealed class WorkoutChipViewModel
{
    private static readonly IBrush NoBorder = Brushes.Transparent;

    public WorkoutChipViewModel(Workout w, PlanStatus? planStatus = null, PlanRisk? risk = null)
    {
        Title = w.Name.Length > 0 ? w.Name : w.TypeLabel;
        var parts = new List<string> { Format.Duration(w.DurationSeconds) };
        if (w.EffectiveTss is { } t) parts.Add($"{(w.TssIsEstimated ? "≈" : "")}{t:0} TSS{(w.TssIsEstimated ? " (estimated)" : "")}");
        Line = string.Join(" · ", parts);
        Text = $"{Format.Duration(w.DurationSeconds)} {Title}";
        RpeText = w.EffectiveRpe is { } r ? r.ToString(CultureInfo.CurrentCulture) : "?";
        RpeBrush = w.EffectiveRpe is { } r2 ? Palette.ForRpe(r2) : Palette.Warning;
        Background = Palette.ForType(w.TypeKey);
        BorderBrush = NoBorder;
        ToolTip = $"{Title}\n{w.TypeLabel}, {w.StartLocal.ToString("t", CultureInfo.CurrentCulture)}\n{Line}\n" +
                  (w.EffectiveRpe is { } r3 ? $"RPE {r3} – {Format.Rpe(r3)}" : "No RPE yet: click the day to enter it");

        if (planStatus is { } status)
        {
            IsPlanned = true;
            Background = Palette.Card;
            BorderBrush = Palette.PlannedBorder;
            ShowRpe = !w.IsRestDay;
            var mark = status switch
            {
                PlanStatus.Done => "✓ ",
                PlanStatus.Missed => "✗ ",
                PlanStatus.Skipped => "– ",
                _ => "",
            };
            // Italics and the outline mark it as planned, so no "Plan:" prefix eating the space.
            Text = w.IsRestDay ? $"{mark}Rest day" : $"{mark}{Format.Duration(w.DurationSeconds)} {Title}";
            Opacity = status == PlanStatus.Upcoming ? 1.0 : 0.5;
            if (risk != null && status == PlanStatus.Upcoming)
            {
                // This ride would take the ratio above the green zone: red outline and a "!" badge.
                IsRisky = true;
                ShowRpe = false; // the "!" badge takes its place
                BorderBrush = Palette.ZoneVeryHigh;
            }
            ToolTip = $"Planned: {Title}\n" + (w.IsRestDay ? "Rest day" : $"{Line} · RPE {w.EffectiveRpe}") + "\n" + status switch
            {
                PlanStatus.Done => "Done: a workout was recorded that day.",
                PlanStatus.Missed => "Nothing was recorded that day.",
                PlanStatus.Skipped => "You skipped this one.",
                _ => "Not done yet. Planned rides don't count towards the ratio.",
            } + (IsRisky ? $"\n⚠ Reconsider: this ride would push your {risk!.Describe()} above 1.3." : "");
        }
    }

    public bool IsPlanned { get; }
    public bool IsRisky { get; }
    public bool ShowRpe { get; } = true;
    public double Opacity { get; } = 1.0;
    public IBrush BorderBrush { get; }

    public string Title { get; }
    public string Line { get; }
    /// <summary>"1:15 Track cycling" for the one-line chip.</summary>
    public string Text { get; }
    public string RpeText { get; }
    public IBrush RpeBrush { get; }
    public IBrush Background { get; }
    public string ToolTip { get; }
}

/// <summary>A day in the month grid.</summary>
public sealed class DayCellViewModel : ReactiveObject
{
    public const int MaxChips = 2;

    private bool _isSelected;
    private IReadOnlyList<WorkoutChipViewModel> _chips = Array.Empty<WorkoutChipViewModel>();
    private string _moreText = "";
    private AcwrDay? _rpe;
    private AcwrDay? _tss;

    public DayCellViewModel(DateOnly date, bool isCurrentMonth, bool isToday, Action<DayCellViewModel> select)
    {
        Date = date;
        IsCurrentMonth = isCurrentMonth;
        IsToday = isToday;
        SelectCommand = ReactiveCommand.Create(() => select(this));
    }

    public DateOnly Date { get; }
    public string DayNumber => Date.Day == 1
        ? Date.ToString("MMM d", CultureInfo.CurrentCulture)
        : Date.Day.ToString(CultureInfo.CurrentCulture);
    public bool IsCurrentMonth { get; }
    public bool IsToday { get; }
    public double Opacity => IsCurrentMonth ? 1.0 : 0.45;
    public ReactiveCommand<Unit, Unit> SelectCommand { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => this.RaiseAndSetIfChanged(ref _isSelected, value);
    }

    public IReadOnlyList<WorkoutChipViewModel> Chips
    {
        get => _chips;
        private set => this.RaiseAndSetIfChanged(ref _chips, value);
    }

    public string MoreText
    {
        get => _moreText;
        private set
        {
            this.RaiseAndSetIfChanged(ref _moreText, value);
            this.RaisePropertyChanged(nameof(HasMore));
        }
    }

    public bool HasMore => MoreText.Length > 0;

    public void SetWorkouts(IReadOnlyList<Workout> workouts, IReadOnlyList<(Workout Plan, PlanStatus Status)>? planned = null,
        PlanRisk? risk = null)
    {
        planned ??= Array.Empty<(Workout, PlanStatus)>();
        // Recorded workouts first; plans that are done drop to the end.
        var chips = workouts.Select(w => new WorkoutChipViewModel(w))
            .Concat(planned.OrderBy(p => p.Status == PlanStatus.Done)
                .Select(p => new WorkoutChipViewModel(p.Plan, p.Status, p.Plan.IsRestDay ? null : risk)))
            .ToList();
        int total = chips.Count;
        Chips = chips.Take(MaxChips).ToList();
        MoreText = total > MaxChips ? $"+{total - MaxChips} more" : "";
        var tss = workouts.Sum(w => w.EffectiveTss ?? 0);
        // "≈" when part of the day's TSS is estimated from power and FTP.
        DayTssText = tss > 0 ? $"{(workouts.Any(w => w.TssIsEstimated) ? "≈" : "")}{tss:0} TSS" : "";
        this.RaisePropertyChanged(nameof(DayTssText));
    }

    /// <summary>The day's total TSS, shown next to the date.</summary>
    public string DayTssText { get; private set; } = "";

    private string _missingTag = "";

    /// <summary>"No TSS" / "No RPE" while workouts missing that value are highlighted, otherwise empty.</summary>
    public string MissingTag
    {
        get => _missingTag;
        set
        {
            if (_missingTag == value) return;
            this.RaiseAndSetIfChanged(ref _missingTag, value);
            this.RaisePropertyChanged(nameof(IsMissingHighlighted));
            this.RaisePropertyChanged(nameof(ShowDayTss));
        }
    }

    public bool IsMissingHighlighted => MissingTag.Length > 0;
    public bool ShowDayTss => !IsMissingHighlighted;

    /// <summary>Recorded ratios (<paramref name="projected"/> false), or projected ones for future days with planned rides.</summary>
    public void SetRatios(AcwrDay? rpe, AcwrDay? tss, bool projected = false)
    {
        _rpe = rpe;
        _tss = tss;
        IsProjected = projected;
        this.RaisePropertyChanged(nameof(RpePillBackground));
        this.RaisePropertyChanged(nameof(RpePillForeground));
        this.RaisePropertyChanged(nameof(TssPillBackground));
        this.RaisePropertyChanged(nameof(TssPillForeground));
        this.RaisePropertyChanged(nameof(RpeRatioText));
        this.RaisePropertyChanged(nameof(RpeRatioBrush));
        this.RaisePropertyChanged(nameof(TssRatioText));
        this.RaisePropertyChanged(nameof(TssRatioBrush));
        this.RaisePropertyChanged(nameof(ShowRatios));
        this.RaisePropertyChanged(nameof(RatioToolTip));
    }

    public bool ShowRatios => _rpe is not null || _tss is not null;

    /// <summary>True when the pills show a projection (future day, planned rides assumed done).</summary>
    public bool IsProjected { get; private set; }

    // Projected pills are drawn as outlines rather than marked with "≈", which keeps them short enough to read in
    // a narrow day.
    public string RpeRatioText => "RPE " + Format.Ratio(_rpe?.Ratio);
    public IBrush RpeRatioBrush => BrushFor(_rpe);
    public string TssRatioText => "TSS " + Format.Ratio(_tss?.Ratio);
    public IBrush TssRatioBrush => BrushFor(_tss);

    // Projected pills are outlined; recorded ones are filled.
    public IBrush RpePillBackground => IsProjected ? Palette.Card : RpeRatioBrush;
    public IBrush RpePillForeground => IsProjected ? RpeRatioBrush : Brushes.White;
    public IBrush TssPillBackground => IsProjected ? Palette.Card : TssRatioBrush;
    public IBrush TssPillForeground => IsProjected ? TssRatioBrush : Brushes.White;

    public string RatioToolTip => IsProjected
        ? $"Projected ratio on {Date.ToString("D", CultureInfo.CurrentCulture)} if you do your planned rides\n" +
          $"Session RPE: {Format.Ratio(_rpe?.Ratio)}\nTSS: {Format.Ratio(_tss?.Ratio)}"
        :
        $"Acute:chronic ratio on {Date.ToString("D", CultureInfo.CurrentCulture)}\n" +
        $"Session RPE: {Format.Ratio(_rpe?.Ratio)}{(_rpe is { HasEnoughHistory: false } ? " (still building history)" : "")}\n" +
        $"TSS: {Format.Ratio(_tss?.Ratio)}{(_tss is { HasEnoughHistory: false } ? " (still building history)" : "")}";

    private static IBrush BrushFor(AcwrDay? d) =>
        d is { HasEnoughHistory: true } ? Palette.For(AcwrCalculator.Classify(d.Ratio)) : Palette.ZoneNone;
}

/// <summary>The weekly totals column at the end of each calendar row.</summary>
public sealed class WeekSummaryViewModel : ReactiveObject
{
    private string _hours = "";
    private string _rpeLoad = "";
    private string _tss = "";
    private string _count = "";

    public WeekSummaryViewModel(DateOnly weekStart) => WeekStart = weekStart;

    public DateOnly WeekStart { get; }

    public string Hours { get => _hours; private set => this.RaiseAndSetIfChanged(ref _hours, value); }
    public string RpeLoad { get => _rpeLoad; private set => this.RaiseAndSetIfChanged(ref _rpeLoad, value); }
    public string Tss { get => _tss; private set => this.RaiseAndSetIfChanged(ref _tss, value); }
    public string Count { get => _count; private set => this.RaiseAndSetIfChanged(ref _count, value); }

    public void Update(IReadOnlyList<Workout> week, int upcomingPlans = 0)
    {
        Hours = Format.Hours(week.Sum(w => w.DurationSeconds));
        RpeLoad = "sRPE " + Format.Whole(week.Sum(w => w.SessionRpeLoad ?? 0));
        Tss = "TSS " + Format.Whole(week.Sum(w => w.EffectiveTss ?? 0));
        Count = week.Count switch { 0 => "No workouts", 1 => "1 workout", _ => $"{week.Count} workouts" } +
                (upcomingPlans > 0 ? $" · {upcomingPlans} planned" : "");
        HasWorkouts = week.Count > 0;
        this.RaisePropertyChanged(nameof(HasWorkouts));
    }

    public bool HasWorkouts { get; private set; }
}

/// <summary>The ratio card for one metric in the day panel.</summary>
public sealed class AcwrSummaryViewModel : ReactiveObject
{
    private string _ratio = "–";
    private IBrush _ratioBrush = Palette.ZoneNone;
    private string _zone = "";
    private string _acuteChronic = "";
    private string _note = "";

    private readonly Func<Color> _seriesColor;

    public AcwrSummaryViewModel(string label, Func<Color> seriesColor, Action? toggleMissing = null)
    {
        Label = label;
        _seriesColor = seriesColor;
        ShowMissingCommand = ReactiveCommand.Create(() => toggleMissing?.Invoke());
    }

    private string _missingNote = "";
    private int _missingCount;
    private bool _isHighlighting;

    /// <summary>"N workouts … have no TSS …", or empty.</summary>
    public string MissingNote
    {
        get => _missingNote;
        private set
        {
            this.RaiseAndSetIfChanged(ref _missingNote, value);
            this.RaisePropertyChanged(nameof(HasMissing));
        }
    }

    public bool HasMissing => MissingNote.Length > 0;

    /// <summary>True while those workouts are highlighted on the calendar.</summary>
    public bool IsHighlighting
    {
        get => _isHighlighting;
        set
        {
            this.RaiseAndSetIfChanged(ref _isHighlighting, value);
            this.RaisePropertyChanged(nameof(ShowMissingText));
        }
    }

    public string ShowMissingText => IsHighlighting ? "Stop highlighting" : _missingCount == 1 ? "Show it" : "Show them";

    /// <summary>Highlights (or stops highlighting) the workouts that are missing this value.</summary>
    public ReactiveCommand<Unit, Unit> ShowMissingCommand { get; }

    public string Label { get; }
    public IBrush SeriesBrush => new SolidColorBrush(_seriesColor());

    /// <summary>Re-reads theme-dependent colours.</summary>
    public void RefreshTheme() => this.RaisePropertyChanged(nameof(SeriesBrush));

    public string Ratio { get => _ratio; private set => this.RaiseAndSetIfChanged(ref _ratio, value); }
    public IBrush RatioBrush { get => _ratioBrush; private set => this.RaiseAndSetIfChanged(ref _ratioBrush, value); }
    public string Zone { get => _zone; private set => this.RaiseAndSetIfChanged(ref _zone, value); }
    public string AcuteChronic { get => _acuteChronic; private set => this.RaiseAndSetIfChanged(ref _acuteChronic, value); }

    public string Note
    {
        get => _note;
        private set
        {
            this.RaiseAndSetIfChanged(ref _note, value);
            this.RaisePropertyChanged(nameof(HasNote));
        }
    }

    public bool HasNote => Note.Length > 0;

    /// <param name="projected">A future day: the ratio assumes the planned rides happen.</param>
    public void Update(AcwrDay? day, AcwrOptions opt, int missing, string missingWhat, bool projected = false)
    {
        if (day is null)
        {
            Ratio = "–";
            RatioBrush = Palette.ZoneNone;
            Zone = "No ratio for this day yet";
            AcuteChronic = "";
            Note = "";
            SetMissing(missing, missingWhat, opt);
            return;
        }

        var zone = AcwrCalculator.Classify(day.Ratio);
        Ratio = Format.Ratio(day.Ratio);
        RatioBrush = day.HasEnoughHistory ? Palette.For(zone) : Palette.ZoneNone;
        Zone = day.Ratio is null ? "No load in the chronic window"
            : day.HasEnoughHistory ? Palette.Describe(zone)
            : "Still building history";
        if (projected)
        {
            Ratio = "≈" + Ratio;
            Zone = "Projected with your planned rides · " + Zone;
            Note = "";
            SetMissing(0, missingWhat, opt);
            return;
        }
        AcuteChronic = $"Acute {Format.Whole(day.Acute)} / day   ·   Chronic {Format.Whole(day.Chronic)} / day";

        var notes = new List<string>();
        if (!day.HasEnoughHistory)
            notes.Add($"Fewer than {opt.ChronicDays} days of data before this day, so the ratio isn't reliable yet.");
        Note = string.Join("\n", notes);
        SetMissing(missing, missingWhat, opt);
    }

    private void SetMissing(int missing, string missingWhat, AcwrOptions opt)
    {
        _missingCount = missing;
        MissingNote = missing switch
        {
            0 => "",
            1 => $"1 workout in the last {opt.ChronicDays} days has no {missingWhat}, so it counts as zero.",
            _ => $"{missing} workouts in the last {opt.ChronicDays} days have no {missingWhat}, so they count as zero.",
        };
        this.RaisePropertyChanged(nameof(ShowMissingText));
    }
}

/// <summary>One metric's numbers in the load table.</summary>
public sealed record LoadNumberRow(string Metric, IBrush MetricBrush, string Acute, string Chronic, string Ratio, IBrush RatioBrush);

/// <summary>One method (EWMA or rolling averages) in the load table.</summary>
/// <param name="UseCommand">Switches the app to this method (shown as "use this" when it isn't in use).</param>
public sealed record LoadMethodSection(string Name, bool IsActive, IReadOnlyList<LoadNumberRow> Rows,
    ReactiveCommand<Unit, Unit>? UseCommand = null)
{
    public bool CanUse => !IsActive && UseCommand != null;
}

/// <summary>
/// The selected day's acute and chronic loads and ratios by both methods, for both metrics, in load per day.
/// </summary>
public sealed class LoadNumbersViewModel : ReactiveObject
{
    private static IBrush RpeBrush => new SolidColorBrush(Palette.RpeSeries);
    private static IBrush TssBrush => new SolidColorBrush(Palette.TssSeries);

    private string _title = "";
    private string _dayLoad = "";
    private IReadOnlyList<LoadMethodSection> _sections = Array.Empty<LoadMethodSection>();

    public string Title { get => _title; private set => this.RaiseAndSetIfChanged(ref _title, value); }
    public string DayLoad { get => _dayLoad; private set => this.RaiseAndSetIfChanged(ref _dayLoad, value); }
    public IReadOnlyList<LoadMethodSection> Sections { get => _sections; private set => this.RaiseAndSetIfChanged(ref _sections, value); }

    /// <summary>Called when you pick a method from this panel.</summary>
    public Action<AcwrMethod>? UseMethod { get; set; }

    private ReactiveCommand<Unit, Unit>? _useEwma, _useRolling;

    /// <param name="showBoth">False when only one method is offered: then only that one is listed.</param>
    public void Update(DateOnly date, AcwrOptions opt, AcwrDay? ewmaRpe, AcwrDay? ewmaTss, AcwrDay? rollingRpe, AcwrDay? rollingTss,
        bool showBoth = true)
    {
        Title = $"Load on {date.ToString("ddd, MMM d", CultureInfo.CurrentCulture)}";
        var day = ewmaRpe ?? rollingRpe;
        var dayT = ewmaTss ?? rollingTss;
        DayLoad = day is null && dayT is null
            ? "No numbers for this day yet."
            : $"This day: session RPE {Format.Whole(day?.Load ?? 0)}  ·  TSS {Format.Whole(dayT?.Load ?? 0)}";

        LoadNumberRow Row(string metric, IBrush brush, AcwrDay? d) => new(
            metric, brush,
            d is null ? "–" : Format.Whole(d.Acute),
            d is null ? "–" : Format.Whole(d.Chronic),
            Format.Ratio(d?.Ratio),
            d is { HasEnoughHistory: true } ? Palette.For(AcwrCalculator.Classify(d.Ratio)) : Palette.Muted);

        var rollingName = $"Rolling averages ({opt.AcuteDays} ÷ {opt.ChronicDays} days{(opt.Uncoupled ? ", uncoupled" : "")})";
        _useEwma ??= ReactiveCommand.Create(() => UseMethod?.Invoke(AcwrMethod.Ewma));
        _useRolling ??= ReactiveCommand.Create(() => UseMethod?.Invoke(AcwrMethod.RollingAverage));
        Sections = new[]
        {
            new LoadMethodSection($"EWMA ({opt.AcuteDays} / {opt.ChronicDays} days)", opt.Method == AcwrMethod.Ewma, new[]
            {
                Row("Session RPE", RpeBrush, ewmaRpe),
                Row("TSS", TssBrush, ewmaTss),
            }, _useEwma),
            new LoadMethodSection(rollingName, opt.Method == AcwrMethod.RollingAverage, new[]
            {
                Row("Session RPE", RpeBrush, rollingRpe),
                Row("TSS", TssBrush, rollingTss),
            }, _useRolling),
        };
        if (!showBoth) Sections = Sections.Where(x => x.IsActive).Select(x => x with { UseCommand = null }).ToList();
    }
}
