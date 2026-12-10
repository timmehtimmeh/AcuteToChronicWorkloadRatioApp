using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive;
using AcwrApp.Core;
using ReactiveUI;

namespace AcwrApp.ViewModels;

/// <summary>A ride with a power curve that can be compared against the best curve.</summary>
public sealed record PowerRideChoice(Workout Ride, string Label);

/// <summary>A row of the key-durations table: best power, the selected ride's power, and the ride as % of best.</summary>
public sealed record PowerKeyRow(string Duration, string Best, string BestDate, string Ride, string Percent);

/// <summary>
/// The Power tab: your power curve (best power for every duration over a window), an FTP estimate from it, and
/// where a selected ride falls on that curve.
/// </summary>
public sealed class PowerViewModel : ReactiveObject
{
    private static readonly int[] KeyDurations = { 5, 60, 300, 1200, 3600 };
    private static readonly int[] WindowDays = { 42, 90, 365, 0 };

    private readonly MainWindowViewModel _host;
    private int _windowIndex = 1;
    private IReadOnlyList<CurvePoint> _best = Array.Empty<CurvePoint>();
    private IReadOnlyList<CurvePoint> _ride = Array.Empty<CurvePoint>();
    private FtpEstimate? _estimate;
    private PowerModel? _model;
    private int _rideIndex = -1;
    private string _fetchStatus = "";
    private bool _isFetching;
    private int _missing;

    public PowerViewModel(MainWindowViewModel host)
    {
        _host = host;
        UseEstimateCommand = ReactiveCommand.Create(() =>
        {
            if (_estimate?.Ftp is { } f) _host.Ftp = f;
        });
        var canFetch = this.WhenAnyValue(x => x.IsFetching, x => x.MissingCount, (busy, n) => !busy && n > 0);
        FetchCommand = ReactiveCommand.CreateFromTask(() => _host.FetchDetailsAsync(), canFetch);
        OpenRideCommand = ReactiveCommand.Create<Workout>(_host.GoToRide);
    }

    // ---- Window ----

    public IReadOnlyList<string> WindowOptions { get; } = new[] { "Last 42 days", "Last 90 days", "Last 365 days", "All time" };

    public int WindowIndex
    {
        get => _windowIndex;
        set { this.RaiseAndSetIfChanged(ref _windowIndex, value); Refresh(); }
    }

    // ---- Curves ----

    public IReadOnlyList<CurvePoint> BestCurve { get => _best; private set => this.RaiseAndSetIfChanged(ref _best, value); }
    public IReadOnlyList<CurvePoint> RideCurve { get => _ride; private set => this.RaiseAndSetIfChanged(ref _ride, value); }
    public bool HasCurve => BestCurve.Count > 0;
    public bool HasModel => _model != null;
    public bool HasNoCurve => !HasCurve;

    /// <summary>The smooth curve fitted to your bests (null when there isn't enough data to fit it).</summary>
    public PowerModel? Model => _model;
    public double? CurrentFtp => _host.Ftp is { } f ? (double)f : null;

    // ---- FTP estimate ----

    public string EstimateTitle => _estimate?.Ftp is { } f ? $"Estimated FTP: {f} W" : "Estimated FTP: not enough data yet";

    public string EstimateDetails
    {
        get
        {
            if (_estimate == null) return "";
            var lines = new List<string>();
            if (_estimate.Ftp is not null) lines.Add($"From {_estimate.Method}.");
            if (_estimate.Best20Min is { } b20) lines.Add($"Best 20 minutes: {b20:0} W.");
            if (_model is { } m)
                lines.Add($"Fitted curve: CP {m.Cp:0} W · W′ {m.WPrime / 1000:0.0} kJ" +
                          (m.A > 0 ? $" · about {m.PowerAt(3600):0} W for an hour" : "") +
                          $". It's typically within {m.TypicalErrorPercent:0.0}% of your bests.");
            else if (_estimate.CriticalPower is { } cp && _estimate.WPrime is { } wp)
                lines.Add($"Critical power model ({_estimate.ModelPoints} efforts of 3–20 min): CP {cp:0} W, W′ {wp / 1000:0.0} kJ.");
            else if (_estimate.Ftp is null)
                lines.Add("Needs hard efforts of 3–20 minutes or longer in rides with power.");
            if (_estimate.Ftp is { } f && CurrentFtp is { } cur)
                lines.Add(Math.Abs(f - cur) < 1 ? "Matches your FTP setting." : $"Your FTP setting is {cur:0} W ({f - cur:+0;-0} W).");
            return string.Join("\n", lines);
        }
    }

    public bool CanUseEstimate => _estimate?.Ftp is { } f && (CurrentFtp is not { } c || Math.Abs(f - c) >= 1);
    public string UseEstimateText => _estimate?.Ftp is { } f ? $"Use {f} W as my FTP" : "";
    public ReactiveCommand<Unit, Unit> UseEstimateCommand { get; }

    // ---- The ride being compared ----

    public ObservableCollection<PowerRideChoice> RidesOnDay { get; } = new();
    public bool HasRidesOnDay => RidesOnDay.Count > 0;

    public int RideIndex
    {
        get => _rideIndex;
        set
        {
            this.RaiseAndSetIfChanged(ref _rideIndex, value);
            UpdateRide();
        }
    }

    public Workout? SelectedRide => _rideIndex >= 0 && _rideIndex < RidesOnDay.Count ? RidesOnDay[_rideIndex].Ride : null;

    public string RideHeading => SelectedRide is { } r
        ? $"{(r.Name.Length > 0 ? r.Name : r.TypeLabel)}, {r.StartLocal.ToString("ddd MMM d", CultureInfo.CurrentCulture)}"
        : "";

    public string DayNote => HasRidesOnDay ? ""
        : $"No ride with power data on {_host.SelectedDate.ToString("ddd, MMM d", CultureInfo.CurrentCulture)}. " +
          "Pick a day with a power-meter ride in the calendar to see where it falls on your curve.";

    public IReadOnlyList<PowerKeyRow> KeyRows
    {
        get
        {
            var rows = new List<PowerKeyRow>();
            foreach (var d in KeyDurations)
            {
                var b = BestCurve.FirstOrDefault(p => p.Seconds == d);
                if (b == null) continue;
                var r = SelectedRide?.PowerCurve?.GetValueOrDefault(d);
                rows.Add(new PowerKeyRow(
                    PowerCurve.Label(d),
                    $"{b.Watts:0} W",
                    b.Source?.StartLocal.ToString("MMM d", CultureInfo.CurrentCulture) ?? "",
                    r is > 0 ? $"{r:0} W" : "–",
                    r is > 0 ? $"{r / b.Watts * 100:0}%" : ""));
            }
            return rows;
        }
    }

    // ---- Fetching detailed power data from Garmin ----

    public int MissingCount { get => _missing; private set { this.RaiseAndSetIfChanged(ref _missing, value); this.RaisePropertyChanged(nameof(MissingText)); this.RaisePropertyChanged(nameof(HasMissing)); } }
    public bool HasMissing => MissingCount > 0 || IsFetching;
    public string MissingText => IsFetching ? FetchStatus
        : MissingCount == 1 ? "1 synced ride with power doesn't have its detailed power data yet."
        : $"{MissingCount} synced rides with power don't have their detailed power data yet.";

    public bool IsFetching
    {
        get => _isFetching;
        internal set { this.RaiseAndSetIfChanged(ref _isFetching, value); this.RaisePropertyChanged(nameof(MissingText)); this.RaisePropertyChanged(nameof(HasMissing)); }
    }

    public string FetchStatus
    {
        get => _fetchStatus;
        internal set { this.RaiseAndSetIfChanged(ref _fetchStatus, value); this.RaisePropertyChanged(nameof(MissingText)); }
    }

    public ReactiveCommand<Unit, Unit> FetchCommand { get; }

    /// <summary>From the power curve's hover box: go to the ride behind a best.</summary>
    public ReactiveCommand<Workout, Unit> OpenRideCommand { get; }

    // ---- Refreshing ----

    /// <summary>Recomputes the best curve and estimate (after syncs, imports, undo, FTP changes…).</summary>
    public void Refresh()
    {
        var today = _host.TodayDate;
        int days = WindowDays[Math.Clamp(WindowIndex, 0, WindowDays.Length - 1)];
        var rides = _host.LiveWorkouts.Where(w => w.PowerCurve != null && (days == 0 || w.Date > today.AddDays(-days)));
        BestCurve = PowerCurve.Best(rides);
        _estimate = BestCurve.Count > 0 ? FtpEstimator.Estimate(BestCurve) : null;
        _model = PowerModel.Fit(BestCurve);
        MissingCount = ActivityDetailFetcher.PowerCandidates(_host.LiveWorkouts, today).Count;
        RefreshDay(keepRide: true);
        RaiseAll();
    }

    /// <summary>The selected day changed: list its rides with power and compare the first.</summary>
    public void RefreshDay(bool keepRide = false)
    {
        var keep = keepRide ? SelectedRide : null;
        RidesOnDay.Clear();
        foreach (var w in _host.LiveWorkouts.Where(w => w.Date == _host.SelectedDate && w.PowerCurve != null).OrderBy(w => w.StartLocal))
            RidesOnDay.Add(new PowerRideChoice(w, $"{(w.Name.Length > 0 ? w.Name : w.TypeLabel)} ({w.StartLocal.ToString("t", CultureInfo.CurrentCulture)})"));
        int idx = keep != null ? RidesOnDay.ToList().FindIndex(c => c.Ride.Id == keep.Id) : -1;
        _rideIndex = idx >= 0 ? idx : (RidesOnDay.Count > 0 ? 0 : -1);
        this.RaisePropertyChanged(nameof(RideIndex));
        this.RaisePropertyChanged(nameof(HasRidesOnDay));
        this.RaisePropertyChanged(nameof(DayNote));
        UpdateRide();
    }

    /// <summary>Shows a particular ride on the curve.</summary>
    public void Show(Workout ride)
    {
        RefreshDay();
        int idx = RidesOnDay.ToList().FindIndex(c => c.Ride.Id == ride.Id);
        if (idx >= 0) RideIndex = idx;
    }

    private void UpdateRide()
    {
        RideCurve = SelectedRide is { } r ? PowerCurve.Of(r) : Array.Empty<CurvePoint>();
        this.RaisePropertyChanged(nameof(RideHeading));
        this.RaisePropertyChanged(nameof(KeyRows));
    }

    private void RaiseAll()
    {
        foreach (var n in new[] { nameof(HasCurve), nameof(HasNoCurve), nameof(Model), nameof(HasModel), nameof(CurrentFtp),
                     nameof(EstimateTitle), nameof(EstimateDetails), nameof(CanUseEstimate), nameof(UseEstimateText), nameof(KeyRows) })
            this.RaisePropertyChanged(n);
    }
}
