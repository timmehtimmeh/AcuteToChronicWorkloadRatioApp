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

    /// <param name="changed">Called after an edit; the flag says whether the load changed (vs. just notes).</param>
    public WorkoutViewModel(Workout model, Action<WorkoutViewModel, bool> changed)
    {
        Model = model;
        _changed = changed;
        _tssText = model.TssOverride is { } t ? t.ToString("0.#", CultureInfo.CurrentCulture) : "";
        _notes = model.Notes;
        _name = model.Name;
        _durationMinutes = (decimal)Math.Round(model.DurationMinutes, 1);

        RpeOptions = Enumerable.Range(1, 10).Select(i => new RpeOptionViewModel(i, this)).ToList();
        ClearRpeCommand = ReactiveCommand.Create(() => SetRpe(null));
        RemoveCommand = ReactiveCommand.Create(() => { Model.IsDeleted = true; _changed(this, true); });
        SyncRpeButtons();
    }

    public Workout Model { get; }

    public IReadOnlyList<RpeOptionViewModel> RpeOptions { get; }
    public ReactiveCommand<Unit, Unit> ClearRpeCommand { get; }
    public ReactiveCommand<Unit, Unit> RemoveCommand { get; }

    public bool IsManual => Model.Source == WorkoutSource.Manual;
    public bool IsNotManual => !IsManual;

    public string Title => Model.Name.Length > 0 ? Model.Name : Model.TypeLabel;

    public string Subtitle
    {
        get
        {
            var source = Model.Source switch
            {
                WorkoutSource.Garmin => "Garmin Connect",
                WorkoutSource.FitFile => "FIT file",
                WorkoutSource.Csv => "CSV",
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
        ? $"{r} – {Format.Rpe(r)}" + (Model.RpeFromWatch ? " (from your watch)" : "")
        : "Not entered yet";

    public string SessionRpeText => Model.SessionRpeLoad is { } l
        ? $"Session RPE load: {Format.Whole(l)}  ({Model.EffectiveRpe} × {Model.DurationMinutes:0} min)"
        : "Pick an effort to count this workout in the RPE ratio.";

    public bool NeedsRpe => Model.EffectiveRpe is null;

    public void SetRpe(int? value)
    {
        Model.Rpe = value;
        SyncRpeButtons();
        RaiseLoadProperties();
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
            _changed(this, false);
        }
    }

    private void RaiseLoadProperties()
    {
        this.RaisePropertyChanged(nameof(Rpe));
        this.RaisePropertyChanged(nameof(RpeText));
        this.RaisePropertyChanged(nameof(SessionRpeText));
        this.RaisePropertyChanged(nameof(NeedsRpe));
        this.RaisePropertyChanged(nameof(EffectiveTssText));
    }
}
