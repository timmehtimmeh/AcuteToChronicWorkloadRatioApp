using System.Globalization;
using System.Reactive;
using System.Reactive.Linq;
using AcwrApp.Core;
using ReactiveUI;

namespace AcwrApp.ViewModels;

/// <summary>
/// Settings → Garmin → Import from Garmin: how far back to fetch (the last N days, two dates, or everything), an
/// Import now button, and filters that leave out virtual rides and/or anything that isn't a ride.
/// </summary>
public sealed class GarminImportViewModel : ReactiveObject
{
    private readonly MainWindowViewModel _host;
    private readonly AppSettings _s;
    private readonly Action _save;
    private string _status = "", _hereText = "";
    private bool _isBusy;

    public GarminImportViewModel(MainWindowViewModel host, AppSettings settings, Action save)
    {
        _host = host;
        _s = settings;
        _save = save;
        var idle = this.WhenAnyValue(x => x.IsBusy, b => !b);
        ImportNowCommand = ReactiveCommand.CreateFromTask(ImportNowAsync, idle);
        RemoveHereCommand = ReactiveCommand.Create(() =>
        {
            int n = _host.RemoveFilteredHere();
            Status = n == 0 ? "" : $"Removed {n} activities (Ctrl+Z in the main window puts them back).";
            RefreshHere();
        });
        RefreshHere();
    }

    // ---- Period ----

    public IReadOnlyList<string> PeriodOptions { get; } = new[] { "The last … days", "Between two dates", "Everything on Garmin" };

    public int PeriodIndex
    {
        get => (int)_s.GarminPeriod;
        set
        {
            var p = (GarminPeriod)Math.Clamp(value, 0, 2);
            if (p == _s.GarminPeriod) return;
            _s.GarminPeriod = p;
            if (p == GarminPeriod.DateRange)
            {
                _s.ImportFrom ??= new DateOnly(_host.TodayDate.Year - 1, 1, 1);
                _s.ImportTo ??= _host.TodayDate;
                this.RaisePropertyChanged(nameof(FromDate));
                this.RaisePropertyChanged(nameof(ToDate));
            }
            Notify(nameof(PeriodIndex), nameof(IsLastDays), nameof(IsDateRange), nameof(ImportNowText));
        }
    }

    public bool IsLastDays => _s.GarminPeriod == GarminPeriod.LastDays;
    public bool IsDateRange => _s.GarminPeriod == GarminPeriod.DateRange;

    public decimal? Days
    {
        get => _s.FirstSyncDays;
        set
        {
            if (value is not { } v || v < 1 || v > 7300) return;
            _s.FirstSyncDays = (int)v;
            Notify(nameof(Days), nameof(ImportNowText));
        }
    }

    public DateTime? FromDate
    {
        get => _s.ImportFrom?.ToDateTime(TimeOnly.MinValue);
        set
        {
            if (value is not { } d) return;
            _s.ImportFrom = DateOnly.FromDateTime(d);
            if (_s.ImportTo < _s.ImportFrom) { _s.ImportTo = _s.ImportFrom; this.RaisePropertyChanged(nameof(ToDate)); }
            Notify(nameof(FromDate), nameof(ImportNowText));
        }
    }

    public DateTime? ToDate
    {
        get => _s.ImportTo?.ToDateTime(TimeOnly.MinValue);
        set
        {
            if (value is not { } d) return;
            _s.ImportTo = DateOnly.FromDateTime(d);
            if (_s.ImportFrom > _s.ImportTo) { _s.ImportFrom = _s.ImportTo; this.RaisePropertyChanged(nameof(FromDate)); }
            Notify(nameof(ToDate), nameof(ImportNowText));
        }
    }

    /// <summary>"Import the last 365 days now", "Import 1 Jan 2024 – 31 Dec 2025 now", "Import everything now".</summary>
    public string ImportNowText => "Import " + PeriodLabel + " now";

    private string PeriodLabel => _s.GarminPeriod switch
    {
        GarminPeriod.Everything => "everything",
        GarminPeriod.DateRange =>
            $"{(_s.ImportFrom ?? _host.TodayDate).ToString("d MMM yyyy", CultureInfo.CurrentCulture)} – " +
            $"{(_s.ImportTo ?? _host.TodayDate).ToString("d MMM yyyy", CultureInfo.CurrentCulture)}",
        _ => $"the last {_s.FirstSyncDays} days",
    };

    // ---- Filters ----

    public bool SkipVirtual
    {
        get => _s.GarminSkipVirtual;
        set
        {
            if (value == _s.GarminSkipVirtual) return;
            _s.GarminSkipVirtual = value;
            Notify(nameof(SkipVirtual));
            RefreshHere();
        }
    }

    public bool RidesOnly
    {
        get => _s.GarminRidesOnly;
        set
        {
            if (value == _s.GarminRidesOnly) return;
            _s.GarminRidesOnly = value;
            Notify(nameof(RidesOnly));
            RefreshHere();
        }
    }

    /// <summary>"8 virtual rides and 31 other activities already here would be left out now."</summary>
    public string HereText { get => _hereText; private set { this.RaiseAndSetIfChanged(ref _hereText, value); this.RaisePropertyChanged(nameof(HasHere)); } }
    public bool HasHere => HereText.Length > 0;
    public ReactiveCommand<Unit, Unit> RemoveHereCommand { get; }

    public void RefreshHere()
    {
        var (v, n) = _host.CountFilteredHere();
        var parts = new List<string>();
        if (v > 0) parts.Add(v == 1 ? "1 virtual ride" : $"{v} virtual rides");
        if (n > 0) parts.Add(n == 1 ? "1 activity that isn't a ride" : $"{n} activities that aren't rides");
        HereText = parts.Count == 0 ? ""
            : $"Already here from Garmin: {string.Join(" and ", parts)}. The filters only affect what's fetched from now on; remove {(v + n == 1 ? "it" : "them")} too?";
    }

    // ---- Import now ----

    public ReactiveCommand<Unit, Unit> ImportNowCommand { get; }
    public bool IsBusy { get => _isBusy; private set => this.RaiseAndSetIfChanged(ref _isBusy, value); }
    public string Status { get => _status; private set => this.RaiseAndSetIfChanged(ref _status, value); }

    private async Task ImportNowAsync()
    {
        IsBusy = true;
        Status = "Asking Garmin for your activities…";
        // While it runs, show the same progress as the main window's status line ("Found 1,200 activities so far…",
        // "Garmin asked the app to slow down…").
        using var follow = _host.WhenAnyValue(x => x.StatusText).Skip(1).Subscribe(t => { if (IsBusy) Status = t; });
        try
        {
            var (from, to) = _s.GarminSpan(DateTime.Now);
            var label = PeriodLabel;
            var result = await _host.ImportFromGarminAsync(from, to, label);
            Status = _host.StatusText;
        }
        finally
        {
            IsBusy = false;
            RefreshHere();
        }
    }

    private void Notify(params string[] names)
    {
        foreach (var n in names) this.RaisePropertyChanged(n);
        _save();
    }
}
