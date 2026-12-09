using Avalonia.Threading;
using ReactiveUI;

namespace AcwrApp.ViewModels;

/// <summary>
/// The progress ring in the Sync Garmin button. It shows a sync or an import from Garmin (how much of the period the
/// activity list has covered, or spinning when that can't be known), then the background download of GPS tracks and
/// power data (done of total), then a tick for two seconds.
/// </summary>
public partial class MainWindowViewModel
{
    private bool _ringShown, _ringDone;
    private double? _ringValue;
    private DispatcherTimer? _ringDoneTimer;

    public bool ShowSyncRing => _ringShown;
    public bool SyncRingIndeterminate => _ringValue is null;
    public double SyncRingValue => _ringValue ?? 0;
    public bool SyncRingDone => _ringDone;

    public string SyncButtonText =>
        _ringDone ? "Synced"
        : !_ringShown ? "Sync Garmin"
        : _ringValue is { } v ? $"{Math.Floor(v * 100):0} %"
        : "Syncing…";

    /// <summary>While it's working: what it's doing ("Found 1,200 activities so far…", "Downloading ride details…").</summary>
    public string SyncButtonToolTip =>
        !_ringShown || _ringDone ? "Pull new activities (with TSS) from Garmin Connect"
        : !IsBusy && DetailsStatus.Length > 0 ? DetailsStatus
        : StatusText.Length > 0 ? StatusText
        : "Syncing…";

    /// <summary>A sync or import has started.</summary>
    private void RingStart()
    {
        _ringDoneTimer?.Stop();
        _ringShown = true;
        _ringDone = false;
        _ringValue = null;
        RingChanged();
    }

    /// <summary>How far along it is (0–1), or null when that isn't known.</summary>
    private void RingReport(double? value)
    {
        if (!_ringShown || _ringDone) return;
        _ringValue = value;
        RingChanged();
    }

    /// <summary>
    /// The sync, import or download has finished. With <paramref name="more"/> (the GPS track and power download
    /// follows), the ring keeps going; after a failure it goes straight away; otherwise it shows a tick for two seconds.
    /// </summary>
    private void RingFinish(bool ok, bool more = false)
    {
        if (!_ringShown) return;
        if (more)
        {
            _ringValue = null;
            RingChanged();
            return;
        }
        if (!ok)
        {
            RingHide();
            return;
        }
        _ringDone = true;
        RingChanged();
        _ringDoneTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Normal, (_, _) => RingHide());
        _ringDoneTimer.Stop();
        _ringDoneTimer.Start();
    }

    private void RingHide()
    {
        _ringDoneTimer?.Stop();
        _ringShown = _ringDone = false;
        _ringValue = null;
        RingChanged();
    }

    private void RingChanged()
    {
        this.RaisePropertyChanged(nameof(ShowSyncRing));
        this.RaisePropertyChanged(nameof(SyncRingIndeterminate));
        this.RaisePropertyChanged(nameof(SyncRingValue));
        this.RaisePropertyChanged(nameof(SyncRingDone));
        this.RaisePropertyChanged(nameof(SyncButtonText));
        this.RaisePropertyChanged(nameof(SyncButtonToolTip));
    }
}
