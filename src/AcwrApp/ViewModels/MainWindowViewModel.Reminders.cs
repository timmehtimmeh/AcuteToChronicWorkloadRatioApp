using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive;
using AcwrApp.Core;
using AcwrApp.Services;
using AcwrApp.Services.Notifications;
using Avalonia.Threading;
using ReactiveUI;

namespace AcwrApp.ViewModels;

/// <summary>A planned ride waiting for "I did it" / "Skip", shown in the bar under the toolbar.</summary>
public sealed class ReminderItemViewModel : ReactiveObject
{
    private string _text = "";
    private bool _isChecking;
    private bool _offerLog;

    public ReminderItemViewModel(Workout plan, MainWindowViewModel host)
    {
        Plan = plan;
        ConfirmCommand = ReactiveCommand.Create(() => { _ = host.ConfirmPlanAsync(plan); });
        SkipCommand = ReactiveCommand.Create(() => host.SkipPlan(plan));
        LogCommand = ReactiveCommand.Create(() => host.LogFromPlan(plan));
        OpenCommand = ReactiveCommand.Create(() => { host.SelectDateCommand.Execute(plan.Date).Subscribe(); });
    }

    public Workout Plan { get; }
    public string Text { get => _text; set => this.RaiseAndSetIfChanged(ref _text, value); }
    public bool IsChecking { get => _isChecking; set { this.RaiseAndSetIfChanged(ref _isChecking, value); this.RaisePropertyChanged(nameof(IsIdle)); } }
    public bool IsIdle => !IsChecking;

    /// <summary>After Garmin keeps coming up empty, offer to log the ride from the plan instead.</summary>
    public bool OfferLog { get => _offerLog; set => this.RaiseAndSetIfChanged(ref _offerLog, value); }

    public ReactiveCommand<Unit, Unit> ConfirmCommand { get; }
    public ReactiveCommand<Unit, Unit> SkipCommand { get; }
    public ReactiveCommand<Unit, Unit> LogCommand { get; }
    public ReactiveCommand<Unit, Unit> OpenCommand { get; }
}

public sealed partial class MainWindowViewModel
{
    /// <summary>How many times "I did it" checks Garmin before offering to log it from the plan.</summary>
    public const int ConfirmAttempts = 4;
    public static readonly TimeSpan RecheckDelay = TimeSpan.FromMinutes(10);

    private const string ActionDone = "done";
    private const string ActionSkip = "skip";
    private const string ActionLog = "log";

    private readonly INotifier? _notifier;
    private readonly Action<string> _openUrl;
    private DispatcherTimer? _reminderTimer;
    private readonly Dictionary<string, int> _confirmAttempts = new();
    private readonly HashSet<string> _offerLog = new();

    /// <summary>Raised when a notification click should bring the window to the front.</summary>
    public event Action? ShowWindowRequested;

    /// <summary>Planned rides from today or yesterday that have been reminded about and aren't recorded yet.</summary>
    public ObservableCollection<ReminderItemViewModel> Reminders { get; } = new();
    public bool HasReminders => Reminders.Count > 0;

    private void InitReminders()
    {
        if (_notifier != null) _notifier.Activated += (tag, action) => Dispatcher.UIThread.Post(() => OnNotificationAction(tag, action));
        RefreshReminderBar();
        if (_notifier == null) return; // tests and screenshots

        _reminderTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _reminderTimer.Tick += (_, _) => _ = CheckRemindersAsync();
        _reminderTimer.Start();
        Dispatcher.UIThread.Post(() => _ = CheckRemindersAsync(), DispatcherPriority.Background);
    }

    /// <summary>Sends any reminders that are due (called every minute).</summary>
    public async Task CheckRemindersAsync()
    {
        if (!_settings.RemindersEnabled) return;
        var due = ReminderRules.Due(_store.All, DateTime.Now, _settings.ReminderTimeOfDay);
        foreach (var r in due)
        {
            ReminderRules.MarkSent(r);
            var p = r.Plan;
            var when = r.Kind == ReminderKind.SameDay ? "today" : "yesterday";
            var what = $"{p.Name} ({Format.Duration(p.DurationSeconds)}" + (p.EffectiveTss is { } t ? $", ≈{t:0} TSS" : "") + ")";
            var body = $"{what} was planned for {when}, and nothing has come through from Garmin yet." +
                       (_notifier is { SupportsActions: true } ? "" : " Open Workload Ratio to confirm or skip it.");
            if (_notifier != null)
                await _notifier.ShowAsync(p.Id, "Did you do your planned ride?", body, new[]
                {
                    new NotificationAction(ActionDone, "I did it"),
                    new NotificationAction(ActionSkip, "Skip"),
                });
        }
        if (due.Count > 0)
        {
            SaveNow();
            AcceptWithoutUndo();
            RefreshReminderBar();
        }
    }

    private void OnNotificationAction(string tag, string action)
    {
        var plan = _store.Find(tag);
        if (plan == null) return;
        switch (action)
        {
            case ActionDone: _ = ConfirmPlanAsync(plan); break;
            case ActionSkip: SkipPlan(plan); break;
            case ActionLog: LogFromPlan(plan); break;
            default:
                ShowWindowRequested?.Invoke();
                SelectDateCommand.Execute(plan.Date).Subscribe();
                break;
        }
    }

    internal void RefreshReminderBar()
    {
        var today = _today();
        var wanted = _store.Planned
            .Where(p => !p.IsRestDay && p.Date >= today.AddDays(-1) && p.Date <= today)
            .Where(p => _store.StatusOf(p, today) is PlanStatus.Upcoming or PlanStatus.Missed)
            .Where(p => p.PlanRemindersSent > 0 || _confirmAttempts.ContainsKey(p.Id))
            .OrderBy(p => p.StartLocal)
            .ToList();

        foreach (var gone in Reminders.Where(r => !wanted.Contains(r.Plan)).ToList()) Reminders.Remove(gone);
        foreach (var p in wanted)
        {
            var item = Reminders.FirstOrDefault(r => r.Plan == p);
            if (item == null) Reminders.Add(item = new ReminderItemViewModel(p, this));
            var day = p.Date == today ? "today" : "yesterday";
            item.OfferLog = _offerLog.Contains(p.Id);
            item.Text = _confirmAttempts.TryGetValue(p.Id, out var n) && !item.IsChecking
                ? $"Planned {day}: {p.Name}. Garmin hasn't got it yet (checked {n}×)" + (item.OfferLog ? "." : "; checking again shortly.")
                : $"Planned {day}: {p.Name} ({Format.Duration(p.DurationSeconds)}). Not recorded yet. Did you do it?";
        }
        this.RaisePropertyChanged(nameof(HasReminders));
    }

    /// <summary>
    /// "I did it": syncs with Garmin to find the workout. If it isn't there yet (watch not synced), checks again a few
    /// times, then offers to log it from the plan. Without a Garmin key, logs it from the plan straight away.
    /// </summary>
    public async Task ConfirmPlanAsync(Workout plan)
    {
        if (_store.IsDone(plan))
        {
            StatusText = $"{plan.Name} on {plan.Date:ddd, MMM d} is already recorded.";
            RefreshReminderBar();
            return;
        }
        if (!_garmin.HasKey)
        {
            LogFromPlan(plan);
            return;
        }

        var item = Reminders.FirstOrDefault(r => r.Plan == plan);
        if (item != null) { item.IsChecking = true; item.Text = $"Checking Garmin for {plan.Date:ddd, MMM d}…"; }

        // Wait for a sync that's already running rather than starting a second one.
        for (int i = 0; i < 240 && IsBusy; i++) await Task.Delay(500);
        await SyncGarminAsync();
        if (item != null) item.IsChecking = false;

        if (_store.IsDone(plan))
        {
            _confirmAttempts.Remove(plan.Id);
            _offerLog.Remove(plan.Id);
            var found = _store.On(plan.Date).First();
            var msg = $"Found it: {found.Name} ({Format.Duration(found.DurationSeconds)}) on {plan.Date:ddd, MMM d}. The plan is marked done.";
            StatusText = msg;
            if (_notifier != null) await _notifier.ShowAsync(plan.Id, "Workout found ✓", msg, Array.Empty<NotificationAction>());
            RefreshAllDays();
            Select(_selectedDate);
            RefreshReminderBar();
            return;
        }

        int attempts = _confirmAttempts.GetValueOrDefault(plan.Id) + 1;
        _confirmAttempts[plan.Id] = attempts;
        if (attempts < ConfirmAttempts)
        {
            StatusText = $"Garmin has nothing on {plan.Date:ddd, MMM d} yet. Your watch may not have synced; checking again in {RecheckDelay.TotalMinutes:0} minutes.";
            DispatcherTimer.RunOnce(() => _ = ConfirmPlanAsync(plan), RecheckDelay);
        }
        else
        {
            _offerLog.Add(plan.Id);
            var msg = $"Garmin still has no workout on {plan.Date:ddd, MMM d}. Sync your watch, or log the ride from your plan.";
            StatusText = msg;
            if (_notifier != null)
                await _notifier.ShowAsync(plan.Id, "Still nothing from Garmin", msg, new[]
                {
                    new NotificationAction(ActionLog, "Log it from the plan"),
                    new NotificationAction(ActionSkip, "Skip"),
                });
        }
        RefreshReminderBar();
    }

    /// <summary>Records the planned ride as done, using the planned duration, RPE and TSS.</summary>
    public void LogFromPlan(Workout plan)
    {
        if (_store.IsDone(plan)) return;
        _store.Add(new Workout
        {
            Source = WorkoutSource.Manual,
            StartLocal = plan.StartLocal,
            Name = plan.Name,
            TypeKey = plan.TypeKey,
            DurationSeconds = plan.DurationSeconds,
            Rpe = plan.Rpe,
            TssOverride = plan.TssOverride,
            Notes = "Logged from the plan.",
        });
        _confirmAttempts.Remove(plan.Id);
        _offerLog.Remove(plan.Id);
        SaveNow();
        RefreshAllDays();
        Recompute();
        Select(_selectedDate);
        RefreshReminderBar();
        StatusText = $"Logged {plan.Name} on {plan.Date:ddd, MMM d} from your plan. It now counts towards the ratio.";
        Checkpoint($"log {plan.Name} from the plan");
    }

    public void SkipPlan(Workout plan)
    {
        plan.PlanSkipped = true;
        _confirmAttempts.Remove(plan.Id);
        _offerLog.Remove(plan.Id);
        SaveNow();
        RefreshAllDays();
        Recompute();
        Select(_selectedDate);
        RefreshReminderBar();
        StatusText = $"Skipped {plan.Name} on {plan.Date:ddd, MMM d}.";
        Checkpoint($"skip {plan.Name}");
    }

    // ---- Settings: reminders and background ----

    public bool RemindersEnabled
    {
        get => _settings.RemindersEnabled;
        set { _settings.RemindersEnabled = value; this.RaisePropertyChanged(); SaveSettings(); }
    }

    /// <summary>"19:00". Ignored until it's a valid 24-hour time.</summary>
    public string ReminderTimeText
    {
        get => _settings.ReminderTime;
        set
        {
            if (TimeOnly.TryParseExact(value?.Trim(), new[] { "H:mm", "HH:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
            {
                _settings.ReminderTime = t.ToString("HH:mm", CultureInfo.InvariantCulture);
                SaveSettings();
            }
            this.RaisePropertyChanged();
        }
    }

    public bool KeepRunningInTray
    {
        get => _settings.KeepRunningInTray;
        set { _settings.KeepRunningInTray = value; this.RaisePropertyChanged(); SaveSettings(); }
    }

    public bool StartAtLogin
    {
        get => AutoStart.IsEnabled;
        set
        {
            if (!AutoStart.Set(value)) StatusText = "Couldn't change the start-at-sign-in setting.";
            this.RaisePropertyChanged();
        }
    }

    public string NotificationNote => _notifier switch
    {
        { SupportsActions: true } => "Reminders appear as system notifications with I did it and Skip buttons.",
        MacNotifier => "On macOS the notification can't carry buttons; use the bar at the top of the window to confirm or skip.",
        _ => "System notifications aren't available here; reminders appear in the bar at the top of the window.",
    };
}
