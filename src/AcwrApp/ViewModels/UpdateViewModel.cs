using System.Reactive;
using AcwrApp.Services;
using ReactiveUI;
using Velopack;

namespace AcwrApp.ViewModels;

/// <summary>
/// Update checks against GitHub Releases. When a newer version is found it asks first; nothing is downloaded or
/// installed without a click.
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

    public UpdateViewModel(UpdateService service, Action<string> openUrl)
    {
        _service = service;
        _openUrl = openUrl;
        var notBusy = this.WhenAnyValue(x => x.State, s => s is not (UpdateState.Checking or UpdateState.Downloading));
        CheckCommand = ReactiveCommand.CreateFromTask(() => CheckAsync(userAsked: true), notBusy);
        DownloadCommand = ReactiveCommand.CreateFromTask(DownloadAsync, notBusy);
        RestartCommand = ReactiveCommand.Create(() => { if (_update != null) _service.InstallAndRestart(_update); });
        InstallOnExitCommand = ReactiveCommand.Create(() =>
        {
            if (_update == null) return;
            _service.InstallOnExit(_update);
            Message = $"Version {AvailableVersion} will be installed when you quit the app.";
            Dismiss();
        });
        DismissCommand = ReactiveCommand.Create(Dismiss);
        WhatsNewCommand = ReactiveCommand.Create(() => _openUrl(AvailableVersion.Length > 0
            ? UpdateService.ReleasePage(AvailableVersion) : UpdateService.ReleasesUrl));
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
            this.RaisePropertyChanged(nameof(BarText));
        }
    }

    public string Message { get => _message; private set => this.RaiseAndSetIfChanged(ref _message, value); }
    public int Progress { get => _progress; private set { this.RaiseAndSetIfChanged(ref _progress, value); this.RaisePropertyChanged(nameof(BarText)); } }

    public bool ShowBar => !_dismissed && State is UpdateState.Available or UpdateState.Downloading or UpdateState.Ready;
    public bool IsAvailable => State == UpdateState.Available;
    public bool IsDownloading => State == UpdateState.Downloading;
    public bool IsReady => State == UpdateState.Ready;

    public string BarText => State switch
    {
        UpdateState.Available => $"Version {AvailableVersion} is available (you have {CurrentVersion}). Download it?",
        UpdateState.Downloading => $"Downloading version {AvailableVersion}… {Progress}%",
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
                Message = "Updates work in a copy installed from the GitHub Releases page; this copy was built from source.";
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
            }
        }
        catch (Exception ex)
        {
            State = UpdateState.Idle;
            if (userAsked) Message = "Couldn't check for updates: " + ex.Message;
        }
    }

    private async Task DownloadAsync()
    {
        if (_update == null) return;
        State = UpdateState.Downloading;
        Progress = 0;
        try
        {
            await _service.DownloadAsync(_update, p => Avalonia.Threading.Dispatcher.UIThread.Post(() => Progress = p), CancellationToken.None);
            State = UpdateState.Ready;
            Message = $"Version {AvailableVersion} is ready to install.";
        }
        catch (Exception ex)
        {
            State = UpdateState.Available;
            Message = "The download failed: " + ex.Message;
        }
    }

    private void Dismiss()
    {
        _dismissed = true;
        this.RaisePropertyChanged(nameof(ShowBar));
    }
}
