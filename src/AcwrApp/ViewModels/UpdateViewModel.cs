using System.Reactive;
using AcwrApp.Core;
using AcwrApp.Services;
using ReactiveUI;
using Velopack;

namespace AcwrApp.ViewModels;

/// <summary>
/// Update checks against GitHub Releases. With automatic updates on (the default), a newer version is downloaded
/// quietly and installed when you quit, or straight away when the window is put away in the tray (the app restarts
/// into the tray). With them off, it asks before downloading and you choose when to install.
/// </summary>
public sealed class UpdateViewModel : ReactiveObject
{
    public enum UpdateState { Idle, Checking, Available, Downloading, Ready, Error }

    private readonly UpdateService _service;
    private readonly Action<string> _openUrl;
    private UpdateInfo? _update;
    private UpdateState _state = UpdateState.Idle;
    private string _message = "";
    private int _progress;
    private bool _dismissed;
    private bool _installWhenQuitting;
    private readonly AppSettings? _settings;
    private readonly Action? _saveSettings;

    /// <param name="beforeRestart">Saves everything before the app restarts to install.</param>
    /// <param name="isBusy">A sync or import is running: wait before restarting for an update.</param>
    public UpdateViewModel(UpdateService service, Action<string> openUrl, AppSettings? settings = null,
        Action? saveSettings = null, Action? beforeRestart = null, Func<bool>? isBusy = null)
    {
        _service = service;
        _openUrl = openUrl;
        _settings = settings;
        _saveSettings = saveSettings;
        _beforeRestart = beforeRestart;
        _isBusy = isBusy;
        var notBusy = this.WhenAnyValue(x => x.State, s => s is not (UpdateState.Checking or UpdateState.Downloading));
        CheckCommand = ReactiveCommand.CreateFromTask(() => CheckAsync(userAsked: true), notBusy);
        DownloadCommand = ReactiveCommand.CreateFromTask(DownloadAsync, notBusy);
        RestartCommand = ReactiveCommand.Create(() =>
        {
            if (_update == null) return;
            _beforeRestart?.Invoke();
            RememberWindow?.Invoke();
            _service.InstallAndRestart(_update);
        });
        InstallOnExitCommand = ReactiveCommand.Create(() =>
        {
            if (_update == null) return;
            // Velopack's updater only waits a minute for the app to exit, so it's started as the app quits.
            _installWhenQuitting = true;
            Say($"Version {AvailableVersion} will be installed when you quit the app.", $"Version {AvailableVersion} installs when you quit");
            Dismiss();
        });
        DismissCommand = ReactiveCommand.Create(Dismiss);
        WhatsNewCommand = ReactiveCommand.Create(() => _openUrl(AvailableVersion.Length > 0
            ? UpdateService.ReleasePage(AvailableVersion) : UpdateService.ReleasesUrl));
    }

    private readonly Action? _beforeRestart;

    /// <summary>Notes whether the window is open and where, so the new version opens it the same way.</summary>
    public Action? RememberWindow { get; set; }
    private readonly Func<bool>? _isBusy;

    /// <summary>Is the main window put away (in the tray)? Set by the app. A good moment to restart for an update.</summary>
    public Func<bool>? IsInBackground { get; set; }

    /// <summary>Download and install updates without asking (Settings → Updates). On unless you turn it off.</summary>
    public bool AutoUpdate
    {
        get => _settings?.AutoUpdate ?? false;
        set
        {
            if (_settings == null || value == _settings.AutoUpdate) return;
            _settings.AutoUpdate = value;
            _saveSettings?.Invoke();
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(BarText));
            if (value && State == UpdateState.Available) _ = DownloadAsync();
            else if (value && State == UpdateState.Ready) _installWhenQuitting = true;
        }
    }

    public string CurrentVersion => _service.CurrentVersion;
    public string VersionText => $"Version {CurrentVersion}";
    public bool IsInstalled => _service.IsInstalled;

    public string AvailableVersion => _update?.TargetFullRelease.Version.ToString() ?? "";

    public UpdateState State
    {
        get => _state;
        private set
        {
            this.RaiseAndSetIfChanged(ref _state, value);
            this.RaisePropertyChanged(nameof(ShowBar));
            this.RaisePropertyChanged(nameof(IsAvailable));
            this.RaisePropertyChanged(nameof(IsDownloading));
            this.RaisePropertyChanged(nameof(IsReady));
            this.RaisePropertyChanged(nameof(ShowInstallWhenQuitting));
            this.RaisePropertyChanged(nameof(BarText));
        }
    }

    /// <summary>The full message, for Settings → Updates and the status bar's tooltip.</summary>
    public string Message
    {
        get => _message;
        private set
        {
            _brief = null;
            this.RaiseAndSetIfChanged(ref _message, value);
            this.RaisePropertyChanged(nameof(BriefMessage));
        }
    }

    private string? _brief;

    /// <summary>A short form of <see cref="Message"/> that fits in the status bar.</summary>
    public string BriefMessage => _brief ?? _message;

    private void Say(string message, string brief)
    {
        Message = message;
        _brief = brief;
        this.RaisePropertyChanged(nameof(BriefMessage));
    }
    public int Progress { get => _progress; private set { this.RaiseAndSetIfChanged(ref _progress, value); this.RaisePropertyChanged(nameof(BarText)); } }

    // With automatic updates, the download happens quietly: the bar only appears once it's ready.
    public bool ShowBar => !_dismissed && (State is UpdateState.Available or UpdateState.Ready
                                           || State == UpdateState.Downloading && !AutoUpdate);
    public bool ShowInstallWhenQuitting => IsReady && !AutoUpdate;
    public bool IsAvailable => State == UpdateState.Available;
    public bool IsDownloading => State == UpdateState.Downloading;
    public bool IsReady => State == UpdateState.Ready;

    public string BarText => State switch
    {
        UpdateState.Available => $"Version {AvailableVersion} is available (you have {CurrentVersion}). Download it?",
        UpdateState.Downloading => $"Downloading version {AvailableVersion}… {Progress}%",
        UpdateState.Ready when AutoUpdate => $"Version {AvailableVersion} is downloaded. It installs when you quit, or when you close the window to the tray.",
        UpdateState.Ready => $"Version {AvailableVersion} is downloaded and ready to install.",
        _ => "",
    };

    public ReactiveCommand<Unit, Unit> CheckCommand { get; }
    public ReactiveCommand<Unit, Unit> DownloadCommand { get; }
    public ReactiveCommand<Unit, Unit> RestartCommand { get; }
    public ReactiveCommand<Unit, Unit> InstallOnExitCommand { get; }
    public ReactiveCommand<Unit, Unit> DismissCommand { get; }
    public ReactiveCommand<Unit, Unit> WhatsNewCommand { get; }

    /// <summary>Looks for a newer release. Background checks stay quiet unless they find one.</summary>
    public async Task CheckAsync(bool userAsked)
    {
        if (!_service.IsInstalled)
        {
            if (userAsked)
                Say("Updates work in a copy installed from the GitHub Releases page; this copy was built from source.", "Updates need an installed copy");
            return;
        }
        if (State is UpdateState.Downloading or UpdateState.Ready) return;

        State = UpdateState.Checking;
        Message = userAsked ? "Checking GitHub for a new version…" : Message;
        try
        {
            _update = await _service.CheckAsync();
            this.RaisePropertyChanged(nameof(AvailableVersion));
            if (_update == null)
            {
                State = UpdateState.Idle;
                if (userAsked) Message = $"You have the latest version ({CurrentVersion}).";
            }
            else
            {
                _dismissed = false;
                State = UpdateState.Available;
                Message = $"Version {AvailableVersion} is available.";
                if (AutoUpdate) await DownloadAsync();
            }
        }
        catch (Exception ex)
        {
            State = UpdateState.Idle;
            if (userAsked) Say("Couldn't check for updates: " + ex.Message, "Couldn't check for updates");
        }
    }

    private async Task DownloadAsync()
    {
        if (_update == null) return;
        State = UpdateState.Downloading;
        Progress = 0;
        try
        {
            var v = AvailableVersion;
            await _service.DownloadAsync(_update, p => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                Progress = p;
                if (AutoUpdate) Message = $"Downloading version {v}… {p}%";
            }), CancellationToken.None);
            State = UpdateState.Ready;
            if (AutoUpdate)
            {
                _installWhenQuitting = true;
                Say($"Version {AvailableVersion} is downloaded. It installs when you quit, or when you close the window to the tray.",
                    $"Version {AvailableVersion} installs when you quit");
                OnWentToBackground(); // already in the tray: install now
            }
            else Message = $"Version {AvailableVersion} is ready to install.";
        }
        catch (Exception ex)
        {
            State = UpdateState.Available;
            Say("The download failed: " + ex.Message.TrimEnd('.') + "." + (AutoUpdate ? " It will try again at the next check." : ""), "Update download failed");
        }
    }

    /// <summary>The app is quitting: start the installer now if an update is waiting for this.</summary>
    public void OnQuitting()
    {
        if (_update != null && State == UpdateState.Ready && _installWhenQuitting) _service.InstallOnExit(_update);
    }

    /// <summary>
    /// The window was put away in the tray (or the app is running there): with automatic updates and one downloaded,
    /// restart into the tray on the new version. Waits for a running sync or import to finish first.
    /// </summary>
    public void OnWentToBackground()
    {
        if (_update == null || State != UpdateState.Ready || !AutoUpdate || IsInBackground?.Invoke() != true) return;
        if (_isBusy?.Invoke() == true)
        {
            Avalonia.Threading.DispatcherTimer.RunOnce(OnWentToBackground, TimeSpan.FromMinutes(2));
            return;
        }
        _beforeRestart?.Invoke();
        RememberWindow?.Invoke();
        _service.InstallAndRestart(_update, new[] { AutoStart.BackgroundArg });
    }

    private void Dismiss()
    {
        _dismissed = true;
        this.RaisePropertyChanged(nameof(ShowBar));
    }
}
