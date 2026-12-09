using System.Globalization;
using System.Reactive;
using AcwrApp.Core;
using Avalonia.Media;
using ReactiveUI;

namespace AcwrApp.ViewModels;

/// <summary>A compact workout line inside a calendar day.</summary>
public sealed class WorkoutChipViewModel
{
    public WorkoutChipViewModel(Workout w)
    {
        Title = w.Name.Length > 0 ? w.Name : w.TypeLabel;
        var parts = new List<string> { Format.Duration(w.DurationSeconds) };
        if (w.EffectiveTss is { } t) parts.Add($"{t:0} TSS");
        Line = string.Join(" · ", parts);
        Text = $"{Format.Duration(w.DurationSeconds)} {Title}";
        RpeText = w.EffectiveRpe is { } r ? r.ToString(CultureInfo.CurrentCulture) : "?";
        RpeBrush = w.EffectiveRpe is { } r2 ? Palette.ForRpe(r2) : Palette.Warning;
        Background = Palette.ForType(w.TypeKey);
        ToolTip = $"{Title}\n{w.TypeLabel}, {w.StartLocal.ToString("t", CultureInfo.CurrentCulture)}\n{Line}\n" +
                  (w.EffectiveRpe is { } r3 ? $"RPE {r3} – {Format.Rpe(r3)}" : "No RPE yet: click the day to enter it");
    }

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

    public void SetWorkouts(IReadOnlyList<Workout> workouts)
    {
        Chips = workouts.Take(MaxChips).Select(w => new WorkoutChipViewModel(w)).ToList();
        MoreText = workouts.Count > MaxChips ? $"+{workouts.Count - MaxChips} more" : "";
        var tss = workouts.Sum(w => w.EffectiveTss ?? 0);
        DayTssText = tss > 0 ? $"{tss:0} TSS" : "";
        this.RaisePropertyChanged(nameof(DayTssText));
    }

    /// <summary>The day's total TSS, shown next to the date.</summary>
    public string DayTssText { get; private set; } = "";

    public void SetRatios(AcwrDay? rpe, AcwrDay? tss)
    {
        _rpe = rpe;
        _tss = tss;
        this.RaisePropertyChanged(nameof(RpeRatioText));
        this.RaisePropertyChanged(nameof(RpeRatioBrush));
        this.RaisePropertyChanged(nameof(TssRatioText));
        this.RaisePropertyChanged(nameof(TssRatioBrush));
        this.RaisePropertyChanged(nameof(ShowRatios));
        this.RaisePropertyChanged(nameof(RatioToolTip));
    }

    public bool ShowRatios => _rpe is not null || _tss is not null;

    public string RpeRatioText => "RPE " + Format.Ratio(_rpe?.Ratio);
    public IBrush RpeRatioBrush => BrushFor(_rpe);
    public string TssRatioText => "TSS " + Format.Ratio(_tss?.Ratio);
    public IBrush TssRatioBrush => BrushFor(_tss);

    public string RatioToolTip =>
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

    public void Update(IReadOnlyList<Workout> week)
    {
        Hours = Format.Hours(week.Sum(w => w.DurationSeconds));
        RpeLoad = "sRPE " + Format.Whole(week.Sum(w => w.SessionRpeLoad ?? 0));
        Tss = "TSS " + Format.Whole(week.Sum(w => w.EffectiveTss ?? 0));
        Count = week.Count switch { 0 => "No workouts", 1 => "1 workout", _ => $"{week.Count} workouts" };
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

    public AcwrSummaryViewModel(string label, Color seriesColor)
    {
        Label = label;
        SeriesBrush = new SolidColorBrush(seriesColor);
    }

    public string Label { get; }
    public IBrush SeriesBrush { get; }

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

    public void Update(AcwrDay? day, AcwrOptions opt, int missing, string missingWhat)
    {
        if (day is null)
        {
            Ratio = "–";
            RatioBrush = Palette.ZoneNone;
            Zone = "No ratio for this day yet";
            AcuteChronic = "";
            Note = "";
            return;
        }

        var zone = AcwrCalculator.Classify(day.Ratio);
        Ratio = Format.Ratio(day.Ratio);
        RatioBrush = day.HasEnoughHistory ? Palette.For(zone) : Palette.ZoneNone;
        Zone = day.Ratio is null ? "No load in the chronic window"
            : day.HasEnoughHistory ? Palette.Describe(zone)
            : "Still building history";
        // Shown as weekly equivalents (daily average × 7), which read more naturally than per-day numbers.
        AcuteChronic = $"Acute {Format.Whole(day.Acute * 7)} / wk   ·   Chronic {Format.Whole(day.Chronic * 7)} / wk";

        var notes = new List<string>();
        if (!day.HasEnoughHistory)
            notes.Add($"Fewer than {opt.ChronicDays} days of data before this day, so the ratio isn't reliable yet.");
        if (missing > 0)
            notes.Add(missing == 1
                ? $"1 workout in the last {opt.ChronicDays} days has no {missingWhat}, so it counts as zero."
                : $"{missing} workouts in the last {opt.ChronicDays} days have no {missingWhat}, so they count as zero.");
        Note = string.Join("\n", notes);
    }
}
