using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using AcwrApp.Core;
using AcwrApp.Core.Garmin;
using AcwrApp.Core.Import;
using AcwrApp.Services;
using ReactiveUI;

namespace AcwrApp.ViewModels;

public sealed partial class MainWindowViewModel : ReactiveObject
{
    /// <summary>How many days the chart shows, ending at the last day of the month on screen.</summary>
    public const int ChartDays = 120;

    private readonly WorkoutStore _store;
    private readonly AppSettings _settings;
    private readonly GarminConnectService _garmin;
    private readonly bool _saveEnabled;
    private readonly Func<DateOnly> _today;
    private readonly string? _settingsPath;
    private readonly Subject<Unit> _saveRequests = new();

    private DateOnly _displayMonth;
    private DateOnly _selectedDate;
    private string _statusText = "";
    private bool _isBusy;
    private bool _showRpeSeries = true;
    private bool _showTssSeries = true;
    private IReadOnlyList<AcwrDay> _rpeSeries = Array.Empty<AcwrDay>();
    private IReadOnlyList<AcwrDay> _tssSeries = Array.Empty<AcwrDay>();
    private Dictionary<DateOnly, AcwrDay> _rpeByDate = new();
    private Dictionary<DateOnly, AcwrDay> _tssByDate = new();
    private Dictionary<DateOnly, AcwrDay> _ewmaRpe = new(), _ewmaTss = new(), _rollingRpe = new(), _rollingTss = new();
    private bool _settingFtpFromCode;
    private readonly List<DayCellViewModel> _cells = new();
    private readonly List<WeekSummaryViewModel> _weeks = new();

    public MainWindowViewModel(
        WorkoutStore store,
        AppSettings settings,
        GarminConnectService garmin,
        bool saveEnabled = true,
        Func<DateOnly>? today = null,
        string? settingsPath = null,
        Services.Notifications.INotifier? notifier = null,
        UpdateService? updates = null,
        Action<string>? openUrl = null)
    {
        _store = store;
        _settings = settings;
        _garmin = garmin;
        _garmin.RateLimitWaiting += wait => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            var msg = $"Garmin asked the app to slow down. Carrying on in {wait.TotalSeconds:0} seconds…";
            StatusText = msg;
            if (Power.IsFetching) { Power.FetchStatus = msg; DetailsStatus = msg; }
        });
        _saveEnabled = saveEnabled;
        _today = today ?? (() => DateOnly.FromDateTime(DateTime.Now));
        _settingsPath = settingsPath ?? (saveEnabled ? AppPaths.SettingsFile : null);

        _notifier = notifier;
        Tracks = new TrackStore(AppPaths.TracksDir);
        _openUrl = openUrl ?? (_ => { });
        Update = new UpdateViewModel(updates ?? new UpdateService(), _openUrl, _settings, SaveSettings, SaveNow, () => IsBusy);
        LoadNumbers.UseMethod = m => MethodIndex = m == AcwrMethod.Ewma ? 0 : 1;
        RpeSummary = new AcwrSummaryViewModel("Session RPE", () => Palette.RpeSeries, () => ToggleMissingHighlight(LoadMetric.SessionRpe));
        TssSummary = new AcwrSummaryViewModel("TSS", () => Palette.TssSeries, () => ToggleMissingHighlight(LoadMetric.Tss));

        var today0 = _today();
        _displayMonth = new DateOnly(today0.Year, today0.Month, 1);
        _selectedDate = today0;

        PreviousMonthCommand = ReactiveCommand.Create(() => ShowMonth(_displayMonth.AddMonths(-1)));
        NextMonthCommand = ReactiveCommand.Create(() => ShowMonth(_displayMonth.AddMonths(1)));
        TodayCommand = ReactiveCommand.Create(() => { var t = _today(); ShowMonth(new DateOnly(t.Year, t.Month, 1)); Select(t); });
        AddWorkoutCommand = ReactiveCommand.Create(AddManualWorkout);
        CheckUpdatesCommand = ReactiveCommand.CreateFromTask(() => Update.CheckAsync(userAsked: true));
        var canSync = this.WhenAnyValue(x => x.IsBusy, busy => !busy);
        SyncGarminCommand = ReactiveCommand.CreateFromTask(SyncGarminAsync, canSync);
        FetchFtpCommand = ReactiveCommand.CreateFromTask(() => FetchFtpAsync(quiet: false), canSync);
        SelectDateCommand = ReactiveCommand.Create<DateOnly>(d =>
        {
            if (d.Year != _displayMonth.Year || d.Month != _displayMonth.Month) ShowMonth(new DateOnly(d.Year, d.Month, 1));
            Select(d);
        });

        // Notes are saved a moment after you stop typing; everything else saves almost immediately too.
        _saveRequests.Throttle(TimeSpan.FromMilliseconds(400)).ObserveOn(RxSchedulers.MainThreadScheduler).Subscribe(_ => SaveNow());

        TssEstimator.Apply(_store.All, _settings.Ftp, HrTss);
        BuildCalendar();
        Recompute();
        Select(_selectedDate);
        Plan = new PlanViewModel(this);
        Power = new PowerViewModel(this);
        Power.Refresh();
        InitReminders();
        InitUndo();
        if (_store.Live.Any() == false)
            StatusText = "No workouts yet. Press Sync Garmin to pull them from Garmin Connect, or Import files… for FIT/CSV exports.";
    }

    /// <summary>Called when the system switches between light and dark: rebuilds everything with theme colours.</summary>
    public void OnThemeChanged()
    {
        RefreshAllDays();
        Recompute();
        Select(_selectedDate);
        RpeSummary.RefreshTheme();
        TssSummary.RefreshTheme();
        if (Plan.HasSuggestion) Plan.Suggest();
        _ridesMap?.OnThemeChanged();
    }

    // ---- Tray tooltip ----

    private string _trayToolTip = "Workload Ratio";
    private DateOnly _lastSeenToday;

    /// <summary>"Workload Ratio" plus today's ratios, for the tray icon's hover text.</summary>
    public string TrayToolTip { get => _trayToolTip; private set => this.RaiseAndSetIfChanged(ref _trayToolTip, value); }

    private void UpdateTrayToolTip()
    {
        var today = _today();
        _lastSeenToday = today;
        static string Zone(AcwrDay d) => !d.HasEnoughHistory ? "building" : AcwrCalculator.Classify(d.Ratio) switch
        {
            AcwrZone.Low => "low",
            AcwrZone.Optimal => "green",
            AcwrZone.High => "high",
            AcwrZone.VeryHigh => "spike",
            _ => "",
        };
        var parts = new List<string>();
        if (_rpeByDate.GetValueOrDefault(today) is { Ratio: { } r } rd) parts.Add($"RPE {r:0.00} ({Zone(rd)})");
        if (_tssByDate.GetValueOrDefault(today) is { Ratio: { } t } td) parts.Add($"TSS {t:0.00} ({Zone(td)})");
        // Windows cuts tray tooltips at 127 characters; this stays well under.
        TrayToolTip = "Workload Ratio\n" + (parts.Count > 0 ? "Today: " + string.Join(" · ", parts) : "No ratio yet today");
    }

    /// <summary>Called every minute: after midnight, moves "today" on (calendar highlight, ratios, tooltip).</summary>
    public void CheckDayRollover()
    {
        var today = _today();
        if (today == _lastSeenToday) return;
        var wasShowingToday = _displayMonth.Month == _lastSeenToday.Month && _displayMonth.Year == _lastSeenToday.Year;
        ShowMonth(wasShowingToday ? new DateOnly(today.Year, today.Month, 1) : _displayMonth);
        this.RaisePropertyChanged(nameof(Today));
        RefreshReminderBar();
    }

    // ---- Commands ----

    public ReactiveCommand<Unit, Unit> PreviousMonthCommand { get; }
    public ReactiveCommand<Unit, Unit> NextMonthCommand { get; }
    public ReactiveCommand<Unit, Unit> TodayCommand { get; }
    public ReactiveCommand<Unit, Unit> AddWorkoutCommand { get; }
    public ReactiveCommand<Unit, Unit> SyncGarminCommand { get; }
    public ReactiveCommand<Unit, Unit> FetchFtpCommand { get; }
    public ReactiveCommand<DateOnly, Unit> SelectDateCommand { get; }
    public ReactiveCommand<Unit, Unit> CheckUpdatesCommand { get; }

    public UpdateViewModel Update { get; }

    /// <summary>The Plan tab: suggested rides and go / no-go checks.</summary>
    public PlanViewModel Plan { get; private set; } = null!;

    // ---- Calendar ----

    /// <summary>6 rows of 7 days followed by that week's totals (48 items) for a uniform grid.</summary>
    public ObservableCollection<object> CalendarItems { get; } = new();

    public IReadOnlyList<string> WeekdayHeaders
    {
        get
        {
            var names = CultureInfo.CurrentCulture.DateTimeFormat.AbbreviatedDayNames;
            var list = Enumerable.Range(0, 7).Select(i => names[((int)_settings.WeekStartsOn + i) % 7]).ToList();
            list.Add("Week");
            return list;
        }
    }

    public string MonthTitle => _displayMonth.ToString("MMMM yyyy", CultureInfo.CurrentCulture);

    public DateOnly DisplayMonth => _displayMonth;

    private DateOnly GridStart
    {
        get
        {
            int back = ((int)_displayMonth.DayOfWeek - (int)_settings.WeekStartsOn + 7) % 7;
            return _displayMonth.AddDays(-back);
        }
    }

    private DateOnly GridEnd => GridStart.AddDays(41);

    public void ShowMonth(DateOnly firstOfMonth)
    {
        _displayMonth = new DateOnly(firstOfMonth.Year, firstOfMonth.Month, 1);
        this.RaisePropertyChanged(nameof(MonthTitle));
        this.RaisePropertyChanged(nameof(DisplayMonth));
        BuildCalendar();
        Recompute();
        if (_selectedDate < GridStart || _selectedDate > GridEnd) Select(_displayMonth);
        else Select(_selectedDate);
    }

    private void BuildCalendar()
    {
        ApplyShortWorkoutRpe();
        CalendarItems.Clear();
        _cells.Clear();
        _weeks.Clear();
        var today = _today();
        var start = GridStart;
        for (int row = 0; row < 6; row++)
        {
            for (int col = 0; col < 7; col++)
            {
                var d = start.AddDays(row * 7 + col);
                var cell = new DayCellViewModel(d, d.Month == _displayMonth.Month, d == today, c => Select(c.Date));
                FillCell(cell);
                _cells.Add(cell);
                CalendarItems.Add(cell);
            }
            var week = new WeekSummaryViewModel(start.AddDays(row * 7));
            UpdateWeek(week);
            _weeks.Add(week);
            CalendarItems.Add(week);
        }
    }

    private List<Workout> WorkoutsInWeek(DateOnly start) =>
        _store.Live.Where(w => w.Date >= start && w.Date < start.AddDays(7)).ToList();

    private void RefreshDay(DateOnly date)
    {
        foreach (var c in _cells.Where(c => c.Date == date)) FillCell(c);
        foreach (var w in _weeks.Where(w => date >= w.WeekStart && date < w.WeekStart.AddDays(7))) UpdateWeek(w);
    }

    private void FillCell(DayCellViewModel cell)
    {
        var today = _today();
        cell.SetWorkouts(_store.On(cell.Date).ToList(),
            _store.PlannedOn(cell.Date).Select(p => (p, _store.StatusOf(p, today))).ToList(),
            _risks.GetValueOrDefault(cell.Date));
        cell.MissingTag = MissingTagFor(cell.Date);
    }

    private void UpdateWeek(WeekSummaryViewModel week)
    {
        var today = _today();
        int upcoming = _store.Planned.Count(p => p.Date >= week.WeekStart && p.Date < week.WeekStart.AddDays(7)
                                                 && !p.IsRestDay && _store.StatusOf(p, today) == PlanStatus.Upcoming);
        week.Update(WorkoutsInWeek(week.WeekStart), upcoming);
    }

    /// <summary>Redraws every day and week on screen (after a sync, an import or plan changes).</summary>
    internal void RefreshAllDays()
    {
        foreach (var c in _cells) FillCell(c);
        foreach (var w in _weeks) UpdateWeek(w);
    }

    // ---- Selected day ----

    public DateOnly SelectedDate => _selectedDate;

    public string SelectedDateTitle => _selectedDate.ToString("ddd, MMMM d, yyyy", CultureInfo.CurrentCulture);

    public ObservableCollection<WorkoutViewModel> SelectedWorkouts { get; } = new();

    public bool HasNoSelectedWorkouts => SelectedWorkouts.Count == 0;

    public AcwrSummaryViewModel RpeSummary { get; }
    public AcwrSummaryViewModel TssSummary { get; }

    public void Select(DateOnly date)
    {
        _selectedDate = date;
        foreach (var c in _cells) c.IsSelected = c.Date == date;
        this.RaisePropertyChanged(nameof(SelectedDate));
        this.RaisePropertyChanged(nameof(SelectedDateTitle));

        SelectedWorkouts.Clear();
        var today = _today();
        var done = _store.On(date).ToList();
        var plans = _store.PlannedOn(date).ToList();
        bool expand = done.Count + plans.Count <= 1; // several on a day start collapsed
        foreach (var w in done)
            SelectedWorkouts.Add(new WorkoutViewModel(w, OnWorkoutChanged, expanded: expand || _highlightIds.Contains(w.Id))
            {
                ShowPower = ShowOnPowerCurve,
                ShowMap = r => _ = ShowRideMapAsync(r),
                MissingTag = MissingTagFor(w),
            });
        foreach (var p in plans)
        {
            var vm = new WorkoutViewModel(p, OnWorkoutChanged, _store.StatusOf(p, today),
                plan => _ = ConfirmPlanAsync(plan), SkipPlan, expanded: expand);
            ApplyRisk(vm);
            SelectedWorkouts.Add(vm);
        }
        this.RaisePropertyChanged(nameof(AddButtonText));
        Power?.RefreshDay();
        this.RaisePropertyChanged(nameof(HasNoSelectedWorkouts));
        UpdateSummaries();
    }

    private void OnWorkoutChanged(WorkoutViewModel vm, bool affectsLoad)
    {
        if (vm.Model.IsDeleted)
        {
            SelectedWorkouts.Remove(vm);
            this.RaisePropertyChanged(nameof(HasNoSelectedWorkouts));
        }
        RefreshDay(vm.Model.Date);
        if (affectsLoad) Recompute();
        if (vm.IsPlanned) RefreshReminderBar();
        _saveRequests.OnNext(Unit.Default);
        var (what, key) = Describe(vm);
        Checkpoint(what, key);
    }

    /// <summary>Future days get a planned ride; today and earlier get a workout you did.</summary>
    public string AddButtonText => _selectedDate > _today() ? "+ Plan a ride" : "+ Add workout";

    private string _pendingAddDescription = "add a workout";

    private void AddManualWorkout()
    {
        var w = _selectedDate > _today()
            ? RideCatalog.All.First(o => o.Name == "Endurance" && o.Minutes == 60).ToPlannedWorkout(_selectedDate)
            : new Workout
            {
                Source = WorkoutSource.Manual,
                StartLocal = _selectedDate.ToDateTime(new TimeOnly(12, 0)),
                Name = "Workout",
                TypeKey = "other",
                DurationSeconds = 3600,
            };
        if (w.IsPlanned) w.Name = "Planned ride";
        _pendingAddDescription = w.IsPlanned ? "plan a ride" : "add a workout";
        _store.Add(w);
        RefreshDay(_selectedDate);
        Select(_selectedDate);
        Recompute();
        SaveNow();
        Checkpoint(_pendingAddDescription);
    }

    // ---- Ratio settings ----

    public IReadOnlyList<string> MethodNames { get; } = new[] { "EWMA (weighted)", "Rolling averages" };

    public int MethodIndex
    {
        get => _settings.EffectiveMethod == AcwrMethod.Ewma ? 0 : 1;
        set
        {
            var m = value == 1 ? AcwrMethod.RollingAverage : AcwrMethod.Ewma;
            if (m == _settings.Method) return;
            _settings.Method = m;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(IsRolling));
            SettingsChanged();
        }
    }

    public bool IsRolling => _settings.EffectiveMethod == AcwrMethod.RollingAverage;

    /// <summary>Settings: offer both methods (0), EWMA only (1) or rolling averages only (2).</summary>
    public int MethodChoiceIndex
    {
        get => (int)_settings.MethodChoice;
        set
        {
            var choice = (MethodChoice)Math.Clamp(value, 0, 2);
            if (choice == _settings.MethodChoice) return;
            _settings.MethodChoice = choice;
            if (choice != MethodChoice.Both) _settings.Method = _settings.EffectiveMethod;
            foreach (var name in new[] { nameof(MethodChoiceIndex), nameof(MethodIndex), nameof(IsRolling),
                         nameof(ShowMethodChoice), nameof(ShowUncoupled), nameof(MethodDescription) })
                this.RaisePropertyChanged(name);
            SettingsChanged();
        }
    }

    /// <summary>The equations' numbers with your current windows (Settings → Ratio).</summary>
    public string EquationValues
    {
        get
        {
            var o = _settings.ToOptions().Validated();
            double la = 2.0 / (o.AcuteDays + 1), lc = 2.0 / (o.ChronicDays + 1);
            return $"With your settings, A = {o.AcuteDays} and C = {o.ChronicDays}: λA = 2 ÷ {o.AcuteDays + 1} = {la:0.000} and " +
                   $"λC = 2 ÷ {o.ChronicDays + 1} = {lc:0.000}, so with EWMA today's load makes up {la:P0} of the acute average " +
                   $"and {lc:P1} of the chronic one; with rolling averages, 1/{o.AcuteDays} and 1/{o.ChronicDays}.";
        }
    }

    // The same numbers piece by piece, for the typeset line on the Ratio tab.
    private AcwrOptions EqOptions => _settings.ToOptions().Validated();
    public string EqA => EqOptions.AcuteDays.ToString(CultureInfo.CurrentCulture);
    public string EqC => EqOptions.ChronicDays.ToString(CultureInfo.CurrentCulture);
    public string EqA1 => (EqOptions.AcuteDays + 1).ToString(CultureInfo.CurrentCulture);
    public string EqC1 => (EqOptions.ChronicDays + 1).ToString(CultureInfo.CurrentCulture);
    public string EqLambdaA => (2.0 / (EqOptions.AcuteDays + 1)).ToString("0.000", CultureInfo.CurrentCulture);
    public string EqLambdaC => (2.0 / (EqOptions.ChronicDays + 1)).ToString("0.000", CultureInfo.CurrentCulture);
    public string EqShareA => (2.0 / (EqOptions.AcuteDays + 1)).ToString("P0", CultureInfo.CurrentCulture);
    public string EqShareC => (2.0 / (EqOptions.ChronicDays + 1)).ToString("P1", CultureInfo.CurrentCulture);

    public IReadOnlyList<string> MethodChoiceNames { get; } =
        new[] { "Show both, and let me switch between them", "EWMA (weighted) only", "Rolling averages only" };

    /// <summary>The Method box and "use this" only appear when both methods are offered.</summary>
    public bool ShowMethodChoice => _settings.MethodChoice == MethodChoice.Both;

    /// <summary>"Uncoupled" only matters for rolling averages.</summary>
    public bool ShowUncoupled => _settings.MethodChoice != MethodChoice.EwmaOnly;

    public decimal? AcuteDays
    {
        get => _settings.AcuteDays;
        set
        {
            if (value is not { } v || (int)v == _settings.AcuteDays || v < 1) return;
            _settings.AcuteDays = (int)v;
            this.RaisePropertyChanged();
            SettingsChanged();
        }
    }

    public decimal? ChronicDays
    {
        get => _settings.ChronicDays;
        set
        {
            if (value is not { } v || (int)v == _settings.ChronicDays || v < 2) return;
            _settings.ChronicDays = (int)v;
            this.RaisePropertyChanged();
            SettingsChanged();
        }
    }

    public bool Uncoupled
    {
        get => _settings.Uncoupled;
        set
        {
            if (value == _settings.Uncoupled) return;
            _settings.Uncoupled = value;
            this.RaisePropertyChanged();
            SettingsChanged();
        }
    }

    private void SettingsChanged()
    {
        foreach (var name in new[] { nameof(EquationValues), nameof(EqA), nameof(EqC), nameof(EqA1), nameof(EqC1),
                     nameof(EqLambdaA), nameof(EqLambdaC), nameof(EqShareA), nameof(EqShareC) })
            this.RaisePropertyChanged(name);
        if (_settingsPath != null) _settings.Save(_settingsPath);
        Recompute();
        Checkpoint("change ratio settings", "ratio-settings");
    }

    // ---- Ratios and chart ----

    public IReadOnlyList<AcwrDay> RpeSeries { get => _rpeSeries; private set => this.RaiseAndSetIfChanged(ref _rpeSeries, value); }
    public IReadOnlyList<AcwrDay> TssSeries { get => _tssSeries; private set => this.RaiseAndSetIfChanged(ref _tssSeries, value); }

    public DateOnly ChartTo => _displayMonth.AddMonths(1).AddDays(-1);
    public DateOnly ChartFrom => ChartTo.AddDays(-(ChartDays - 1));
    public DateOnly Today => _today();

    public bool ShowRpeSeries { get => _showRpeSeries; set => this.RaiseAndSetIfChanged(ref _showRpeSeries, value); }
    public bool ShowTssSeries { get => _showTssSeries; set => this.RaiseAndSetIfChanged(ref _showTssSeries, value); }

    public string MethodDescription => _settings.EffectiveMethod == AcwrMethod.Ewma
        ? $"EWMA, {_settings.AcuteDays}-day acute vs {_settings.ChronicDays}-day chronic"
        : $"Rolling {_settings.AcuteDays}-day ÷ {_settings.ChronicDays}-day average{(_settings.Uncoupled ? " (uncoupled)" : "")}";

    public void Recompute()
    {
        ApplyShortWorkoutRpe(); // after any import, sync, undo or restore
        _garminImport?.RefreshHere(); // e.g. after an undo brings filtered activities back
        var opt = _settings.ToOptions();
        var through = _today();
        var live = _store.Live.ToList();
        // Both methods are worked out so the day panel can show them side by side; the chart and the calendar
        // use the one you picked.
        var ewma = opt with { Method = AcwrMethod.Ewma };
        var rolling = opt with { Method = AcwrMethod.RollingAverage };
        _ewmaRpe = AcwrCalculator.Compute(live, LoadMetric.SessionRpe, ewma, through).ToDictionary(d => d.Date);
        _ewmaTss = AcwrCalculator.Compute(live, LoadMetric.Tss, ewma, through).ToDictionary(d => d.Date);
        var rollingRpe = AcwrCalculator.Compute(live, LoadMetric.SessionRpe, rolling, through);
        var rollingTss = AcwrCalculator.Compute(live, LoadMetric.Tss, rolling, through);
        _rollingRpe = rollingRpe.ToDictionary(d => d.Date);
        _rollingTss = rollingTss.ToDictionary(d => d.Date);
        bool isEwma = opt.Method == AcwrMethod.Ewma;
        RpeSeries = isEwma ? _ewmaRpe.Values.OrderBy(d => d.Date).ToList() : rollingRpe;
        TssSeries = isEwma ? _ewmaTss.Values.OrderBy(d => d.Date).ToList() : rollingTss;
        _rpeByDate = RpeSeries.ToDictionary(d => d.Date);
        _tssByDate = TssSeries.ToDictionary(d => d.Date);

        // Future days show a projection when there are planned rides (outlined pills); otherwise they're blank,
        // since they'd only show the ratio decaying towards zero.
        var today = _today();
        ComputeProjection(opt, live);
        UpdateRisks(opt);
        foreach (var c in _cells)
        {
            if (c.Date <= today) c.SetRatios(_rpeByDate.GetValueOrDefault(c.Date), _tssByDate.GetValueOrDefault(c.Date));
            else if (c.Date <= _projectionEnd) c.SetRatios(_projRpe.GetValueOrDefault(c.Date), _projTss.GetValueOrDefault(c.Date), projected: true);
            else c.SetRatios(null, null);
        }

        this.RaisePropertyChanged(nameof(ChartFrom));
        this.RaisePropertyChanged(nameof(ChartTo));
        this.RaisePropertyChanged(nameof(MethodDescription));
        this.RaisePropertyChanged(nameof(FtpStatus));
        UpdateTrayToolTip();
        Plan?.RefreshUpcoming();
        Plan?.RefreshCheck(); // a go / no-go on screen follows method, window and data changes
        Power?.Refresh();
        UpdateSummaries();
        UpdateMissingHighlight();
    }

    private void UpdateSummaries()
    {
        var opt = _settings.ToOptions();
        var live = _store.Live.ToList();
        if (_selectedDate > _today() && (_projRpe.ContainsKey(_selectedDate) || _projTss.ContainsKey(_selectedDate)))
        {
            // A future day with planned rides: show the projection.
            RpeSummary.Update(_projRpe.GetValueOrDefault(_selectedDate), opt, 0, "RPE", projected: true);
            TssSummary.Update(_projTss.GetValueOrDefault(_selectedDate), opt, 0, "TSS", projected: true);
        }
        else
        {
            RpeSummary.Update(_rpeByDate.GetValueOrDefault(_selectedDate), opt,
                AcwrCalculator.MissingInWindow(live, LoadMetric.SessionRpe, _selectedDate, opt.ChronicDays), "RPE");
            TssSummary.Update(_tssByDate.GetValueOrDefault(_selectedDate), opt,
                AcwrCalculator.MissingInWindow(live, LoadMetric.Tss, _selectedDate, opt.ChronicDays), "TSS");
        }
        LoadNumbers.Update(_selectedDate, opt,
            _ewmaRpe.GetValueOrDefault(_selectedDate), _ewmaTss.GetValueOrDefault(_selectedDate),
            _rollingRpe.GetValueOrDefault(_selectedDate), _rollingTss.GetValueOrDefault(_selectedDate),
            showBoth: _settings.MethodChoice == MethodChoice.Both);
    }

    /// <summary>EWMA and rolling-average numbers for the selected day.</summary>
    public LoadNumbersViewModel LoadNumbers { get; } = new();

    // ---- Status ----

    public string StatusText
    {
        get => _statusText;
        set
        {
            this.RaiseAndSetIfChanged(ref _statusText, value);
            this.RaisePropertyChanged(nameof(SyncButtonToolTip));
            this.RaisePropertyChanged(nameof(SyncProgressText));
        }
    }
    public bool IsBusy { get => _isBusy; private set => this.RaiseAndSetIfChanged(ref _isBusy, value); }

    // ---- FTP and estimated TSS ----

    public const string FtpSourceManual = "Manual";
    public const string FtpSourceGarmin = "Garmin";

    /// <summary>Your FTP in watts. Typing one in marks it as yours, so a Garmin sync won't replace it.</summary>
    public decimal? Ftp
    {
        get => _settings.Ftp;
        set
        {
            int? ftp = value is { } v ? (int)Math.Round(v) : null;
            if (ftp == _settings.Ftp) return;
            _settings.Ftp = ftp;
            if (!_settingFtpFromCode)
            {
                _settings.FtpSource = ftp is null ? null : FtpSourceManual;
                _settings.FtpUpdated = DateTime.Now;
            }
            this.RaisePropertyChanged();
            if (_settingsPath != null) _settings.Save(_settingsPath);
            ApplyFtp();
            Checkpoint($"change FTP to {(ftp is { } f ? f + " W" : "none")}", "ftp");
        }
    }

    public string FtpStatus
    {
        get
        {
            int estimated = _store.Live.Count(w => w.TssIsEstimated);
            int powerless = _store.Live.Count(w => w.Tss is null && w.NormalizedPower is null && w.AveragePower is null);
            string source = _settings.Ftp is null ? "No FTP set, so workouts without a TSS can't be estimated."
                : !TssEstimator.IsValidFtp(_settings.Ftp) ? $"FTP must be between {TssEstimator.MinFtp} and {TssEstimator.MaxFtp} W."
                : _settings.FtpSource == FtpSourceGarmin ? $"FTP from Garmin Connect{(_settings.FtpUpdated is { } d ? $", {d:d}" : "")}."
                : "FTP typed in by you (Garmin syncs won't change it; press From Garmin to use Garmin's).";
            return source +
                   $"\nTSS estimated from power for {estimated} workout{(estimated == 1 ? "" : "s")} that had none." +
                   (powerless > 0 ? $"\n{powerless} workout{(powerless == 1 ? " has" : "s have")} no TSS and no power data, so no estimate is possible." : "");
        }
    }

    /// <summary>Re-estimates TSS for every workout without one and refreshes everything that shows TSS.</summary>
    // ---- Settings → Ratio → TSS from heart rate ----

    /// <summary>Heart-rate TSS as set up (null when it's off: no usable LTHR).</summary>
    public HrTssOptions? HrTss => HrTssOptions.From(_settings.Lthr, _settings.HrTssMethod);

    /// <summary>Download workout files for their heart rate too (only when TSS from heart-rate zones is chosen).</summary>
    private bool WantHrSamples => HrTss?.Method == HrTssMethod.Zones;

    /// <summary>
    /// How far back heart rate is downloaded for: the start of Settings → Garmin → Import from Garmin (null for
    /// "Everything on Garmin"). Only the start: syncs keep adding newer activities after a date range ends.
    /// </summary>
    public DateOnly? HrSince
    {
        get
        {
            var from = _settings.GarminSpan(_today().ToDateTime(TimeOnly.MinValue)).From;
            return from == DateTime.MinValue ? null : DateOnly.FromDateTime(from);
        }
    }

    /// <summary>The Import from Garmin period changed: heart rate may now be wanted for more (or fewer) workouts.</summary>
    internal void GarminPeriodChanged() => this.RaisePropertyChanged(nameof(HrTssSummary));

    /// <summary>Lactate threshold heart rate; empty turns TSS from heart rate off.</summary>
    public decimal? Lthr
    {
        get => _settings.Lthr;
        set
        {
            int? v = value is { } d ? (int)Math.Round(d) : null;
            if (v is { } x && !HrTssOptions.IsValidLthr(x)) v = Math.Clamp(x, HrTssOptions.MinLthr, HrTssOptions.MaxLthr);
            if (v == _settings.Lthr) return;
            _settings.Lthr = v;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(HrTss)); // turns the method choice on or off
            HrTssChanged(v is { } b ? $"set LTHR to {b} bpm" : "turn off TSS from heart rate", "lthr");
        }
    }

    public IReadOnlyList<string> HrTssMethodNames { get; } = new[]
    {
        "From average heart rate",
        "From time in heart-rate zones",
    };

    public int HrTssMethodIndex
    {
        get => (int)_settings.HrTssMethod;
        set
        {
            var m = value == 1 ? HrTssMethod.Zones : HrTssMethod.Average;
            if (m == _settings.HrTssMethod) return;
            _settings.HrTssMethod = m;
            this.RaisePropertyChanged();
            HrTssChanged(m == HrTssMethod.Zones ? "estimate TSS from heart-rate zones" : "estimate TSS from average heart rate");
        }
    }

    /// <summary>What heart-rate TSS does to the workouts here, for under the settings.</summary>
    public string HrTssSummary
    {
        get
        {
            var live = _store.All.Where(w => !w.IsDeleted && !w.IsPlanned).ToList();
            bool NoPower(Workout w) => w.NormalizedPower is null && w.AveragePower is null;
            int candidates = live.Count(w => w.Tss is null && NoPower(w) && w.AverageHr is > 0 && w.DurationSeconds > 0);
            if (HrTss is not { } hr)
                return candidates == 0 ? "No workouts here have heart rate without power or a TSS."
                    : $"{candidates:#,0} workouts here have heart rate but no power or TSS. Enter your LTHR to give them one.";
            int fromHr = live.Count(w => w.EstimatedTss is not null && NoPower(w));
            var s = $"{fromHr:#,0} workouts get a TSS from heart rate.";
            if (hr.Method == HrTssMethod.Zones)
            {
                int withSamples = live.Count(w => w.EstimatedTss is not null && NoPower(w) && w.HrHistogram is not null);
                int waiting = ActivityDetailFetcher.HrCandidates(_store.All, HrSince).Count;
                s += $" {withSamples:#,0} from their heart-rate zones, the rest from their average"
                     + (waiting > 0 ? $"; {waiting:#,0} are downloading from Garmin in the background (or will at the next sync), going back as far as Settings → Garmin → Import from Garmin." : ".");
            }
            return s;
        }
    }

    private void HrTssChanged(string undoLabel, string? mergeKey = null)
    {
        if (_settingsPath != null) _settings.Save(_settingsPath);
        TssEstimator.Apply(_store.All, _settings.Ftp, HrTss);
        SaveNow();
        RefreshAllDays();
        Recompute();
        Select(_selectedDate);
        this.RaisePropertyChanged(nameof(HrTssSummary));
        Checkpoint(undoLabel, mergeKey);
        // Zones need each workout's heart rate: fetch the files in the background.
        if (WantHrSamples && ActivityDetailFetcher.HrCandidates(_store.All, HrSince).Count > 0 && _garmin.HasKey) _ = FetchDetailsAsync();
    }

    // ---- Settings → Ratio → Short workouts ----

    private void ApplyShortWorkoutRpe()
    {
        ShortWorkoutRpe.Apply(_store.All, _settings.ShortWorkoutRpeOn ? _settings.ShortWorkoutMinutes : null);
        MissingRpeEstimate.Apply(_store.All, _settings.EstimateMissingRpe); // after the short rule: it gives RPE 1 first
    }

    // ---- Settings → Ratio → Workouts without an RPE ----

    /// <summary>Give workouts with a TSS but no RPE a session-RPE load estimated from their TSS.</summary>
    public bool EstimateMissingRpe
    {
        get => _settings.EstimateMissingRpe;
        set
        {
            if (value == _settings.EstimateMissingRpe) return;
            _settings.EstimateMissingRpe = value;
            this.RaisePropertyChanged();
            ShortWorkoutRuleChanged(value ? "estimate missing RPE from TSS" : "stop estimating missing RPE");
        }
    }

    /// <summary>What the estimate does to the workouts here, for under the switch.</summary>
    public string MissingRpeSummary
    {
        get
        {
            int n = MissingRpeEstimate.CountCovered(_store.All);
            var k = MissingRpeEstimate.RpePerTss(_store.All);
            int recent = _store.All.Count(w => MissingRpeEstimate.Covers(w) && w.Date > TodayDate.AddDays(-_settings.ChronicDays));
            string them = n == 1 ? "1 workout has" : $"{n:#,0} workouts have";
            if (n == 0) return "Every workout with a TSS has an RPE.";
            if (k is null) return $"{them} a TSS but no RPE. Enter RPE on at least 3 workouts that have a TSS so there's something to estimate from.";
            string window = recent > 0 ? $" ({recent:#,0} in the last {_settings.ChronicDays} days)" : "";
            return _settings.EstimateMissingRpe
                ? $"{them} a TSS but no RPE{window}; they count {k:0.0} session-RPE load per TSS point, like your rated workouts."
                : $"{them} a TSS but no RPE{window}, so they count as zero session-RPE load. Your rated workouts average {k:0.0} per TSS point.";
        }
    }

    /// <summary>Count workouts shorter than <see cref="ShortWorkoutMinutes"/> as RPE 1 when they have no RPE.</summary>
    public bool ShortWorkoutRpeOn
    {
        get => _settings.ShortWorkoutRpeOn;
        set
        {
            if (value == _settings.ShortWorkoutRpeOn) return;
            _settings.ShortWorkoutRpeOn = value;
            this.RaisePropertyChanged();
            ShortWorkoutRuleChanged(value ? "count short workouts as RPE 1" : "stop counting short workouts as RPE 1");
        }
    }

    public decimal ShortWorkoutMinutes
    {
        get => _settings.ShortWorkoutMinutes;
        set
        {
            int m = Math.Clamp((int)Math.Round(value), ShortWorkoutRpe.MinMinutes, ShortWorkoutRpe.MaxMinutes);
            if (m == _settings.ShortWorkoutMinutes) return;
            _settings.ShortWorkoutMinutes = m;
            this.RaisePropertyChanged();
            ShortWorkoutRuleChanged($"count workouts under {m} min as RPE 1", "short-minutes");
        }
    }

    /// <summary>What the rule does to the workouts already here, for under the switch.</summary>
    public string ShortWorkoutSummary
    {
        get
        {
            int m = _settings.ShortWorkoutMinutes;
            int n = ShortWorkoutRpe.CountWithoutRpe(_store.All, m);
            string them = n == 1 ? "1 workout" : $"{n:#,0} workouts";
            return n == 0 ? $"No workouts here are under {m} minutes without an RPE."
                : _settings.ShortWorkoutRpeOn ? $"{them} under {m} minutes now {(n == 1 ? "counts" : "count")} as RPE 1, and new ones will too."
                : $"{them} here {(n == 1 ? "is" : "are")} under {m} minutes and {(n == 1 ? "has" : "have")} no RPE.";
        }
    }

    private void ShortWorkoutRuleChanged(string undoLabel, string? mergeKey = null)
    {
        if (_settingsPath != null) _settings.Save(_settingsPath);
        RefreshAllDays();
        Recompute();
        Select(_selectedDate);
        this.RaisePropertyChanged(nameof(ShortWorkoutSummary));
        this.RaisePropertyChanged(nameof(MissingRpeSummary));
        Checkpoint(undoLabel, mergeKey);
    }

    private void ApplyFtp()
    {
        TssEstimator.Apply(_store.All, _settings.Ftp, HrTss);
        RefreshAllDays();
        Recompute();
        Select(_selectedDate);
        this.RaisePropertyChanged(nameof(FtpStatus));
    }

    /// <summary>Reads your cycling FTP from Garmin Connect.</summary>
    public async Task FetchFtpAsync(bool quiet)
    {
        if (!_garmin.HasKey)
        {
            if (!quiet) StatusText = "Add your Garmin Personal API key first (Garmin settings…), or type your FTP in.";
            return;
        }
        try
        {
            if (!quiet) StatusText = "Asking Garmin for your FTP…";
            var ftp = await _garmin.GetFtpAsync(CancellationToken.None);
            if (ftp is null)
            {
                if (!quiet) StatusText = "Garmin didn't return an FTP for you. Type it into the FTP box instead.";
                return;
            }
            bool changed = ftp != _settings.Ftp;
            _settings.FtpSource = FtpSourceGarmin;
            _settings.FtpUpdated = DateTime.Now;
            _settingFtpFromCode = true;
            try { Ftp = ftp; }
            finally { _settingFtpFromCode = false; }
            if (!changed && _settingsPath != null) _settings.Save(_settingsPath);
            this.RaisePropertyChanged(nameof(FtpStatus));
            if (!quiet) StatusText = $"FTP from Garmin: {ftp} W.";
        }
        catch (GarminException ex)
        {
            if (!quiet) StatusText = ex.Message + " You can type your FTP in instead.";
        }
    }

    // ---- Garmin ----

    public bool HasGarminKey => _garmin.HasKey;

    public GarminDialogViewModel CreateGarminDialogViewModel() => new(_garmin, _settings, () =>
    {
        this.RaisePropertyChanged(nameof(HasGarminKey));
        if (_settingsPath != null) _settings.Save(_settingsPath);
        CheckAutoSync(); // e.g. just switched on, and the last sync was long enough ago
    })
    {
        Import = GarminImport,
    };

    private DateTime? _autoSyncFailedUtc;

    /// <summary>
    /// Runs an automatic sync if one is due (called every minute, also while the app is in the tray). Skipped while
    /// something else is busy (a sync, an import); the next check picks it up.
    /// </summary>
    public void CheckAutoSync()
    {
        if (!_garmin.HasKey || IsBusy) return;
        if (AutoSync.IsDue(_settings.AutoSyncHours, _settings.LastSyncUtc, _autoSyncFailedUtc, DateTime.UtcNow))
            _ = SyncCoreAsync(automatic: true);
    }

    public Task SyncGarminAsync() => SyncCoreAsync(automatic: false);

    private async Task SyncCoreAsync(bool automatic)
    {
        if (!_garmin.HasKey)
        {
            StatusText = "Add your Garmin Personal API key first (Garmin settings…).";
            return;
        }
        if (IsBusy && automatic) return;

        IsBusy = true;
        _holdCheckpoints = true;
        RingStart();
        bool ok = false, more = false;
        // Progress messages arrive asynchronously; once the sync has finished (or failed) a late one mustn't
        // overwrite the result.
        bool reporting = true;
        try
        {
            var since = GarminSync.SyncStart(_settings, DateTime.Now);
            var progress = new Progress<string>(s => { if (reporting) StatusText = s; });
            var fraction = new Progress<double?>(f => { if (reporting) RingReport(f); });
            var everything = await GarminSync.FetchSinceAsync(_garmin.GetActivitiesAsync, since, progress, CancellationToken.None, fraction);
            reporting = false;
            var fetched = everything.Where(_settings.KeepFromGarmin).ToList(); // Settings → Garmin filters
            int leftOut = everything.Count - fetched.Count;

            var merge = _store.Merge(fetched);
            // Keep the FTP current unless you typed one in yourself.
            if (_settings.FtpSource != FtpSourceManual) await FetchFtpAsync(quiet: true);
            TssEstimator.Apply(_store.All, _settings.Ftp, HrTss);
            if (GarminSync.Newest(everything) is { } newest && // left-out activities count as seen too
                (_settings.LastSyncedActivityStart is null || newest > _settings.LastSyncedActivityStart))
                _settings.LastSyncedActivityStart = newest;
            if (_settingsPath != null) _settings.Save(_settingsPath);

            SaveNow();
            BuildCalendar();
            Recompute();
            Select(_selectedDate);
            _holdCheckpoints = false;
            Checkpoint("Garmin sync");
            // Fetch power curves and GPS tracks for new activities, in the background.
            more = ActivityDetailFetcher.Candidates(_store.All, _today(), WantHrSamples, HrSince).Count > 0;
            if (more)
                Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = FetchDetailsAsync());
            ok = true;

            _settings.LastSyncUtc = DateTime.UtcNow;
            _autoSyncFailedUtc = null;
            if (_settingsPath != null) _settings.Save(_settingsPath);

            int estimated = fetched.Count(w => w.TssIsEstimated);
            int noTss = fetched.Count(w => w.EffectiveTss is null);
            StatusText = (automatic ? $"Synced with Garmin automatically at {DateTime.Now:t}" : (since == DateTime.MinValue ? "Garmin sync done (everything on Garmin)" : $"Garmin sync done (since {since:d})")) +
                         $": {merge.Added} new, {merge.Updated} updated" + LeftOutText(leftOut) +
                         (merge.SkippedDeleted > 0 ? $", {merge.SkippedDeleted} you'd removed left out" : "") +
                         (estimated > 0 ? $". TSS estimated from power and FTP for {estimated}" : "") +
                         (noTss > 0 ? $". {noTss} without power or TSS: type a TSS in, or rely on RPE for those." : ".");
        }
        catch (GarminException ex)
        {
            reporting = false;
            if (automatic) _autoSyncFailedUtc = DateTime.UtcNow;
            StatusText = (automatic ? "Automatic Garmin sync didn't work (it'll try again shortly): " : "") + ex.Message;
        }
        catch (Exception ex)
        {
            reporting = false;
            if (automatic) _autoSyncFailedUtc = DateTime.UtcNow;
            StatusText = (automatic ? "Automatic Garmin sync didn't work (it'll try again shortly): " : "Garmin sync failed: ") + ex.Message;
        }
        finally
        {
            _holdCheckpoints = false;
            IsBusy = false;
            RingFinish(ok, more);
        }
    }

    // ---- File import ----

    public async Task ImportFilesAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        IsBusy = true;
        try
        {
            StatusText = paths.Count == 1 ? "Reading file…" : $"Reading {paths.Count} files…";
            var (workouts, problems) = await Task.Run(() => ReadFiles(paths));

            // Files picked by hand bring back a workout that was removed (a sync still leaves removed ones out).
            var merge = _store.Merge(workouts, bringBackRemoved: true);
            if (Tracks.SavePending(_store.All) > 0) RaiseTracksChanged();
            TssEstimator.Apply(_store.All, _settings.Ftp, HrTss);
            SaveNow();
            Checkpoint(paths.Count == 1 ? $"import {Path.GetFileName(paths[0])}" : $"import {paths.Count} files");

            // Jump to the newest imported workout if it isn't on screen.
            if (workouts.Count > 0)
            {
                var newest = workouts.Max(w => w.Date);
                if (newest < GridStart || newest > GridEnd) _displayMonth = new DateOnly(newest.Year, newest.Month, 1);
                this.RaisePropertyChanged(nameof(MonthTitle));
                this.RaisePropertyChanged(nameof(DisplayMonth));
                BuildCalendar();
                Recompute();
                Select(newest);
            }

            var msg = $"Imported {workouts.Count} workout{(workouts.Count == 1 ? "" : "s")}: {merge.Added} new, {merge.Updated} matched existing ones";
            if (merge.Restored > 0) msg += $", {merge.Restored} you'd removed brought back";
            if (merge.SkippedDeleted > 0) msg += $", {merge.SkippedDeleted} you'd removed left out";
            if (problems.Count > 0) msg += ". Problems: " + string.Join("; ", problems.Take(3)) + (problems.Count > 3 ? "…" : "");
            StatusText = msg + ".";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static (List<Workout> Workouts, List<string> Problems) ReadFiles(IReadOnlyList<string> paths)
    {
        var all = new List<Workout>();
        var problems = new List<string>();
        foreach (var p in paths)
        {
            var name = Path.GetFileName(p);
            try
            {
                if (Path.GetExtension(p).Equals(".csv", StringComparison.OrdinalIgnoreCase))
                {
                    var csv = CsvImporter.ReadFile(p);
                    if (csv.SkippedRows > 0) problems.Add($"{name}: {csv.SkippedRows} rows without a readable date");
                    all.AddRange(csv.Workouts);
                }
                else if (ActivityFileReader.IsActivityFile(p))
                {
                    var read = ActivityFileReader.ReadFile(p);
                    if (read.Count == 0) problems.Add($"{name}: no activity summary found");
                    all.AddRange(read);
                }
                else problems.Add($"{name}: not a .fit, .gpx, .tcx, .zip or .csv file");
            }
            catch (Exception ex)
            {
                problems.Add($"{name}: {ex.Message}");
            }
        }
        return (all, problems);
    }

    // ---- Saving ----

    public void SaveNow()
    {
        if (!_saveEnabled) return;
        try
        {
            _store.Save();
        }
        catch (Exception ex)
        {
            StatusText = "Couldn't save your workouts: " + ex.Message;
        }
    }
}
