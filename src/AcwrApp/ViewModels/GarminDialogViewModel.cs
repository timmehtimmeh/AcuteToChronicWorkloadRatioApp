using System.Reactive.Linq;
using System.Reactive;
using AcwrApp.Core;
using AcwrApp.Core.Garmin;
using AcwrApp.Services;
using ReactiveUI;

namespace AcwrApp.ViewModels;

/// <summary>The Garmin Connect dialog: save or forget your Personal API key and set how far back to sync.</summary>
public sealed class GarminDialogViewModel : ReactiveObject
{
    private readonly GarminConnectService _garmin;
    private readonly AppSettings _settings;
    private readonly Action _changed;
    private string _keyText = "";
    private string _status = "";
    private bool _isBusy;

    public GarminDialogViewModel(GarminConnectService garmin, AppSettings settings, Action changed)
    {
        _garmin = garmin;
        _settings = settings;
        _changed = changed;

        var canSave = this.WhenAnyValue(x => x.KeyText, x => x.IsBusy,
            (k, busy) => !busy && GarminKey.TryNormalize(k, out _));
        SaveKeyCommand = ReactiveCommand.CreateFromTask(SaveKeyAsync, canSave);
        ForgetKeyCommand = ReactiveCommand.Create(ForgetKey);
        ResyncAllCommand = ReactiveCommand.Create(() =>
        {
            _settings.LastSyncedActivityStart = null;
            _changed();
            Status = "The next sync will fetch the whole period chosen under Import from Garmin again.";
        });
        Status = KeyStatus;
    }

    public string KeyPageUrl => GarminConnectService.KeyPageUrl;

    public string KeyText { get => _keyText; set => this.RaiseAndSetIfChanged(ref _keyText, value); }
    public string Status { get => _status; private set => this.RaiseAndSetIfChanged(ref _status, value); }
    public bool IsBusy { get => _isBusy; private set => this.RaiseAndSetIfChanged(ref _isBusy, value); }

    public bool HasSavedKey => GarminKeyStore.HasSavedKey;

    /// <summary>The Import from Garmin section (period, Import now, filters).</summary>
    public GarminImportViewModel? Import
    {
        get => _import;
        init
        {
            _import = value;
            // An import that comes up to today counts as a sync: refresh the lines under Sync automatically.
            value?.WhenAnyValue(x => x.IsBusy).Where(b => !b).Skip(1).Subscribe(_ =>
            {
                this.RaisePropertyChanged(nameof(LastSyncText));
                this.RaisePropertyChanged(nameof(AutoSyncText));
            });
        }
    }
    private readonly GarminImportViewModel? _import;

    public decimal? FirstSyncDays
    {
        get => _settings.FirstSyncDays;
        set
        {
            if (value is not { } v || v < 30) return;
            _settings.FirstSyncDays = (int)v;
            this.RaisePropertyChanged();
            _changed();
        }
    }

    // ---- Automatic sync ----

    public IReadOnlyList<string> AutoSyncOptions { get; } = AutoSync.IntervalHours.Select(AutoSync.Describe).ToList();

    public int AutoSyncIndex
    {
        get => Math.Max(0, Array.IndexOf(AutoSync.IntervalHours, _settings.AutoSyncHours));
        set
        {
            if (value < 0 || value >= AutoSync.IntervalHours.Length) return;
            _settings.AutoSyncHours = AutoSync.IntervalHours[value];
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(AutoSyncText));
            _changed();
        }
    }

    public string AutoSyncText
    {
        get
        {
            var last = _settings.LastSyncUtc is { } l ? $"Last synced {l.ToLocalTime():g}." : "Not synced yet.";
            if (AutoSync.NextUtc(_settings.AutoSyncHours, _settings.LastSyncUtc, DateTime.UtcNow) is not { } next)
                return last;
            var when = next <= DateTime.UtcNow ? "within a minute" : $"around {next.ToLocalTime():g}";
            return $"{last} Next automatic sync {when}. It also runs while the app is in the tray, but not while the computer is off or asleep; then it catches up when it's back.";
        }
    }

    public string LastSyncText => _settings.LastSyncedActivityStart is { } t
        ? $"Newest activity synced so far: {t:g}. Each sync starts a week before it."
        : "Not synced yet.";

    public ReactiveCommand<Unit, Unit> SaveKeyCommand { get; }
    public ReactiveCommand<Unit, Unit> ForgetKeyCommand { get; }
    public ReactiveCommand<Unit, Unit> ResyncAllCommand { get; }

    private string KeyStatus =>
        GarminKeyStore.HasSavedKey ? $"A key is saved {GarminKeyStore.WhereSaved}. Paste a new one here to replace it."
        : _garmin.HasKey ? $"Using the key from the {GarminKeyStore.EnvVar} environment variable."
        : "No key saved yet.";

    private async Task SaveKeyAsync()
    {
        if (!GarminKey.TryNormalize(KeyText, out var key))
        {
            Status = "That doesn't look like a Garmin API key.";
            return;
        }

        IsBusy = true;
        Status = "Checking the key with Garmin…";
        var previous = GarminKeyStore.Load();
        try
        {
            _garmin.SetKey(key);
            await _garmin.VerifyKeyAsync(CancellationToken.None);
            Status = GarminKeyStore.Save(key)
                ? $"Key saved {GarminKeyStore.WhereSaved}. Close this window and press Sync Garmin."
                : "The key works, but it couldn't be saved to disk. It will be used until you close the app.";
            KeyText = "";
        }
        catch (GarminException ex)
        {
            _garmin.SetKey(previous);
            Status = ex.Message;
        }
        finally
        {
            IsBusy = false;
            this.RaisePropertyChanged(nameof(HasSavedKey));
            _changed();
        }
    }

    private void ForgetKey()
    {
        GarminKeyStore.Clear();
        _garmin.SetKey(GarminKeyStore.Load()); // falls back to the environment variable, if set
        this.RaisePropertyChanged(nameof(HasSavedKey));
        Status = "Saved key deleted. " + KeyStatus;
        _changed();
    }
}
