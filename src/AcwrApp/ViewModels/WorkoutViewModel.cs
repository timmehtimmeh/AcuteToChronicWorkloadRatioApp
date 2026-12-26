using System.Globalization;
using System.Reactive;
using AcwrApp.Core;
using Avalonia.Media;
using ReactiveUI;

namespace AcwrApp.ViewModels;

/// <summary>One of the RPE 1–10 buttons on a workout.</summary>
public sealed class RpeOptionViewModel : ReactiveObject
{
    private bool _isSelected;

    public RpeOptionViewModel(int value, WorkoutViewModel owner)
    {
        Value = value;
        Brush = Palette.ForRpe(value);
        ToolTip = $"{value}: {Format.Rpe(value)}";
        SelectCommand = ReactiveCommand.Create(() => owner.SetRpe(value));
    }

    public int Value { get; }
    public IBrush Brush { get; }
    public string ToolTip { get; }
    public ReactiveCommand<Unit, Unit> SelectCommand { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => this.RaiseAndSetIfChanged(ref _isSelected, value);
    }
}

/// <summary>A workout in the day panel, where you enter RPE, a TSS override and notes.</summary>
public sealed class WorkoutViewModel : ReactiveObject
{
    private readonly Action<WorkoutViewModel, bool> _changed;
    private string _tssText;
    private string _notes;
    private string _name;
    private decimal? _durationMinutes;
    private bool _isExpanded;
    private PlanStatus? _planStatus;

    /// <param name="changed">Called after an edit; the flag says whether the load changed (vs. just notes).</param>
    /// <param name="planStatus">For planned rides: done, missed, skipped or still to come.</param>
    /// <param name="confirm">"I did it" on a planned ride.</param>
    /// <param name="skip">"Skip" on a planned ride.</param>
    /// <param name="expanded">Start expanded (one workout on the day) or collapsed to a summary line.</param>
    public WorkoutViewModel(Workout model, Action<WorkoutViewModel, bool> changed, PlanStatus? planStatus = null,
        Action<Workout>? confirm = null, Action<Workout>? skip = null, bool expanded = true)
    {
        Model = model;
        _changed = changed;
        _planStatus = planStatus;
        _isExpanded = expanded;
        ToggleCommand = ReactiveCommand.Create(() => { IsExpanded = !IsExpanded; });
        ConfirmCommand = ReactiveCommand.Create(() => confirm?.Invoke(Model));
        ShowPowerCommand = ReactiveCommand.Create(() => ShowPower?.Invoke(Model));
        ShowMapCommand = ReactiveCommand.Create(() => ShowMap?.Invoke(Model));
        SwapCommand = ReactiveCommand.Create(() => { if (_alternative != null) _swap?.Invoke(Model, _alternative); });
        SkipCommand = ReactiveCommand.Create(() => skip?.Invoke(Model));
        _tssText = model.TssOverride is { } t ? t.ToString("0.#", CultureInfo.CurrentCulture) : "";
        _notes = model.Notes;
        _name = model.Name;
        _durationMinutes = (decimal)Math.Round(model.DurationMinutes, 1);

        RpeOptions = Enumerable.Range(1, 10).Select(i => new RpeOptionViewModel(i, this)).ToList();
        ClearRpeCommand = ReactiveCommand.Create(() => SetRpe(null));
        RemoveCommand = ReactiveCommand.Create(() => { Model.IsDeleted = true; LastChange = "remove"; _changed(this, true); });
        SyncRpeButtons();
    }

    public Workout Model { get; }

    /// <summary>What the last edit was ("rpe", "tss", "notes", "name", "duration", "remove"), for undo.</summary>
    public string LastChange { get; private set; } = "";

    public IReadOnlyList<RpeOptionViewModel> RpeOptions { get; }
    public ReactiveCommand<Unit, Unit> ClearRpeCommand { get; }
    public ReactiveCommand<Unit, Unit> RemoveCommand { get; }

    public bool IsManual => Model.Source == WorkoutSource.Manual;
    public bool IsNotManual => !IsManual;

    // ---- Collapsing ----

    public ReactiveCommand<Unit, Unit> ToggleCommand { get; }

    /// <summary>Collapsed cards show just <see cref="CollapsedSummary"/>; click the header to expand.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            this.RaiseAndSetIfChanged(ref _isExpanded, value);
            this.RaisePropertyChanged(nameof(IsCollapsed));
            this.RaisePropertyChanged(nameof(ChevronText));
        }
    }

    public bool IsCollapsed => !IsExpanded;
    public string ChevronText => IsExpanded ? "▾" : "▸";

    /// <summary>"1:21 · 61 TSS" for the collapsed header.</summary>
    public string CollapsedSummary
    {
        get
        {
            if (Model.IsRestDay) return "Rest day";
            var parts = new List<string> { Format.Duration(Model.DurationSeconds) };
            if (Model.EffectiveTss is { } t) parts.Add($"{(Model.TssIsEstimated ? "≈" : "")}{t:0} TSS");
            if (Model.StartLocal.TimeOfDay != TimeSpan.Zero && !IsPlanned) parts.Add(Model.StartLocal.ToString("t", CultureInfo.CurrentCulture));
            return string.Join(" · ", parts);
        }
    }

    /// <summary>The badge on the collapsed header: the RPE, or a prompt when it's missing.</summary>
    public string CollapsedRpeText => HasWarning ? "⚠ Too much" : Model.EffectiveRpe is { } r ? $"RPE {r}" : Model.IsRestDay ? "" : "RPE needed";
    public IBrush CollapsedRpeBrush => HasWarning ? Palette.ZoneVeryHigh : Model.EffectiveRpe is { } r ? Palette.ForRpe(r) : Palette.Warning;
    public bool ShowCollapsedRpe => CollapsedRpeText.Length > 0;

    // ---- Planned rides ----

    public bool IsPlanned => Model.IsPlanned;

    /// <summary>Name and duration can be edited for workouts you added and for planned rides.</summary>
    public bool IsEditable => IsManual || IsPlanned;
    public bool IsNotEditable => !IsEditable;

    public PlanStatus? PlanStatus => _planStatus;

    public string PlanStatusText => _planStatus switch
    {
        Core.PlanStatus.Done => "Planned · done ✓",
        Core.PlanStatus.Missed => "Planned · not recorded",
        Core.PlanStatus.Skipped => "Planned · skipped",
        Core.PlanStatus.Upcoming => "Planned · not done yet (doesn't count towards the ratio)",
        _ => "",
    };

    /// <summary>"I did it" / "Skip" show on planned rides from today or earlier that aren't recorded yet.</summary>
    public bool CanConfirm => IsPlanned && !Model.IsRestDay && _planStatus is Core.PlanStatus.Upcoming or Core.PlanStatus.Missed
                              && Model.Date <= DateOnly.FromDateTime(DateTime.Now);

    public ReactiveCommand<Unit, Unit> ConfirmCommand { get; }

    /// <summary>Opens the ride's GPS track on a map.</summary>
    public Action<Workout>? ShowMap { get; init; }
    public bool HasMap => ShowMap != null && (Model.HasTrack || Model.HasGps);
    public ReactiveCommand<Unit, Unit> ShowMapCommand { get; private set; } = null!;

    /// <summary>Opens the Power tab with this ride on the curve.</summary>
    public Action<Workout>? ShowPower { get; init; }
    public bool HasPowerCurve => Model.PowerCurve != null && ShowPower != null;

    /// <summary>The trash can's tooltip: "Remove ride", "Remove run", "Remove walk" or "Remove workout".</summary>
    public string RemoveTip => "Remove " + (Model.IsRestDay ? "rest day" : ActivityNoun(Model));

    /// <summary>What to call a workout in a short label: ride, run, walk, or workout for anything else.</summary>
    public static string ActivityNoun(Workout w)
    {
        if (w.IsRide) return "ride";
        var k = w.TypeKey.ToLowerInvariant();
        if (k.Contains("run")) return "run";       // running, trail_running, treadmill_running, virtual_run…
        if (k.Contains("walk") || k.Contains("hik")) return "walk"; // walking, hiking
        return "workout";
    }

    // Export… on the card: what can be exported. Not for planned rides or rest days.
    public bool CanExport => !Model.IsPlanned && !Model.IsRestDay;

    /// <summary>A planned workout (or rest day) can go to a calendar app as an event.</summary>
    public bool CanExportCalendar => Model.IsPlanned && !Model.IsDeleted;
    public bool CanExportFit => Model.GarminActivityId is not null;
    public bool CanExportGpx => Model.HasTrack;
    public ReactiveCommand<Unit, Unit> ShowPowerCommand { get; }
    public ReactiveCommand<Unit, Unit> SkipCommand { get; }

    // ---- "Reconsider this ride" ----

    private string _warning = "";
    private RideOption? _alternative;
    private Action<Workout, RideOption>? _swap;

    /// <summary>Set when this planned ride would push the ratio above the green zone.</summary>
    public string Warning { get => _warning; private set { this.RaiseAndSetIfChanged(ref _warning, value); this.RaisePropertyChanged(nameof(HasWarning)); } }
    public bool HasWarning => Warning.Length > 0;
    public string SwapText => _alternative is { } a ? (a.IsRest ? "Make it a rest day" : $"Swap for {a.Label}") : "";
    public bool CanSwap => _alternative != null;
    public ReactiveCommand<Unit, Unit> SwapCommand { get; }

    public void SetWarning(string warning, RideOption? alternative, Action<Workout, RideOption>? swap)
    {
        _alternative = alternative;
        _swap = swap;
        Warning = warning;
        this.RaisePropertyChanged(nameof(SwapText));
        this.RaisePropertyChanged(nameof(CanSwap));
        this.RaisePropertyChanged(nameof(CollapsedRpeText));
        this.RaisePropertyChanged(nameof(CollapsedRpeBrush));
        this.RaisePropertyChanged(nameof(ShowCollapsedRpe));
    }

    public string RpeHeading => IsPlanned ? "Planned effort (RPE)" : "Perceived effort (RPE)";
    public string TssHeading => IsPlanned ? "Planned TSS" : "TSS";
    public bool ShowImportedTss => !IsPlanned;
    public bool ShowRpeAndTss => !Model.IsRestDay;

    public string Title => Model.Name.Length > 0 ? Model.Name : Model.TypeLabel;

    public string Subtitle
    {
        get
        {
            if (IsPlanned) return Model.IsRestDay ? "Rest day" : $"{Model.TypeLabel} · {Format.Duration(Model.DurationSeconds)}";
            var source = Model.Source switch
            {
                WorkoutSource.Garmin => "Garmin Connect",
                WorkoutSource.FitFile => "FIT file",
                WorkoutSource.Csv => "CSV",
                WorkoutSource.Strava => "Strava export",
                WorkoutSource.GpsFile => "GPX/TCX file",
                _ => "Added by you",
            };
            return $"{Model.TypeLabel} · {Model.StartLocal.ToString("t", CultureInfo.CurrentCulture)} · " +
                   $"{Format.Duration(Model.DurationSeconds)} · {source}";
        }
    }

    /// <summary>"NP 245 W · IF 0.85 · Avg HR 152 · 32.4 km · Garmin load 180".</summary>
    public string Details
    {
        get
        {
            var parts = new List<string>();
            if (Model.NormalizedPower is { } np) parts.Add($"NP {np:0} W");
            else if (Model.AveragePower is { } ap) parts.Add($"Avg {ap:0} W");
            if (Model.IntensityFactor is { } f) parts.Add($"IF {f:0.00}");
            if (Model.AverageHr is { } hr) parts.Add($"Avg HR {hr:0}");
            if (Model.DistanceMeters is { } d) parts.Add($"{d / 1000:0.0} km");
            if (Model.GarminTrainingLoad is { } gl) parts.Add($"Garmin load {gl:0}");
            return string.Join(" · ", parts);
        }
    }

    public bool HasDetails => Details.Length > 0;

    // ---- RPE ----

    public int? Rpe => Model.EffectiveRpe;

    public string RpeText => Model.EffectiveRpe is { } r
        ? $"{r} – {Format.Rpe(r)}" + (Model.RpeFromWatch ? " (from your watch)" : Model.RpeFromStrava ? " (from Strava)" : Model.RpeFromShortRule ? " (short workout)" : "")
        : "Not entered yet";

    public string SessionRpeText => Model.SessionRpeIsEstimated && Model.SessionRpeLoad is { } e
        ? $"Session RPE load: ≈{Format.Whole(e)}, estimated from its TSS. Pick an effort to use yours instead."
        : Model.SessionRpeLoad is { } l
            ? $"Session RPE load: {Format.Whole(l)}  ({Model.EffectiveRpe} × {Model.DurationMinutes:0} min)"
            : "Pick an effort to count this workout in the RPE ratio.";

    public bool NeedsRpe => Model.EffectiveRpe is null;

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
        }
    }

    public bool IsMissingHighlighted => MissingTag.Length > 0;

    public void SetRpe(int? value)
    {
        Model.Rpe = value;
        SyncRpeButtons();
        RaiseLoadProperties();
        LastChange = "rpe";
        _changed(this, true);
    }

    private void SyncRpeButtons()
    {
        foreach (var o in RpeOptions) o.IsSelected = o.Value == Model.EffectiveRpe;
    }

    // ---- TSS ----

    public string GarminTssText
    {
        get
        {
            var from = Model.Source == WorkoutSource.Garmin ? "Garmin" : "File";
            if (Model.Tss is { } t) return $"{from} TSS: {t:0}";
            if (Model.EstimatedTss is { } e) return $"Estimated TSS: {e:0}, from {Model.EstimatedTssBasis}.";
            if (Model.NormalizedPower is null && Model.AveragePower is null)
                return "No TSS, and no power data to estimate one from.";
            return "No TSS from Garmin. Set your FTP (top of the window) to estimate it from power.";
        }
    }

    public string TssWatermark =>
        Model.Tss is { } t ? $"{t:0} (from {(Model.Source == WorkoutSource.Garmin ? "Garmin" : "file")})"
        : Model.EstimatedTss is { } e ? $"{e:0} (estimated)"
        : "Type a TSS";

    /// <summary>Your TSS override as typed. Empty means "use the imported TSS".</summary>
    public string TssText
    {
        get => _tssText;
        set
        {
            if (Equals(_tssText, value)) return;
            this.RaiseAndSetIfChanged(ref _tssText, value);
            double? parsed = null;
            if (!string.IsNullOrWhiteSpace(value) &&
                double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out var v) && v >= 0 && v < 2000)
                parsed = v;
            if (string.IsNullOrWhiteSpace(value) || parsed != null)
            {
                Model.TssOverride = parsed;
                RaiseLoadProperties();
                LastChange = "tss";
                _changed(this, true);
            }
        }
    }

    public string EffectiveTssText => Model.EffectiveTss is { } t ? $"{(Model.TssIsEstimated ? "≈" : "")}{t:0} TSS" : "No TSS";

    // ---- Manual workouts ----

    public string Name
    {
        get => _name;
        set
        {
            if (Equals(_name, value)) return;
            this.RaiseAndSetIfChanged(ref _name, value);
            Model.Name = value;
            this.RaisePropertyChanged(nameof(Title));
            LastChange = "name";
            _changed(this, false);
        }
    }

    public decimal? DurationMinutes
    {
        get => _durationMinutes;
        set
        {
            if (Equals(_durationMinutes, value)) return;
            this.RaiseAndSetIfChanged(ref _durationMinutes, value);
            if (value is { } m && m >= 0)
            {
                Model.DurationSeconds = (double)m * 60;
                this.RaisePropertyChanged(nameof(Subtitle));
                RaiseLoadProperties();
                LastChange = "duration";
                _changed(this, true);
            }
        }
    }

    public string Notes
    {
        get => _notes;
        set
        {
            if (Equals(_notes, value)) return;
            this.RaiseAndSetIfChanged(ref _notes, value);
            Model.Notes = value;
            LastChange = "notes";
            _changed(this, false);
        }
    }

    private void RaiseLoadProperties()
    {
        this.RaisePropertyChanged(nameof(CollapsedSummary));
        this.RaisePropertyChanged(nameof(CollapsedRpeText));
        this.RaisePropertyChanged(nameof(CollapsedRpeBrush));
        this.RaisePropertyChanged(nameof(ShowCollapsedRpe));
        this.RaisePropertyChanged(nameof(Rpe));
        this.RaisePropertyChanged(nameof(RpeText));
        this.RaisePropertyChanged(nameof(SessionRpeText));
        this.RaisePropertyChanged(nameof(NeedsRpe));
        this.RaisePropertyChanged(nameof(EffectiveTssText));
    }
}
