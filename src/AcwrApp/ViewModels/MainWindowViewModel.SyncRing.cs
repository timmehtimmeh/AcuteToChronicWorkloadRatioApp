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

    /// <summary>Why the last download stopped, kept on show in Settings until the next sync or download starts.</summary>
    private string _ringNote = "";

    /// <summary>Whether Settings → Garmin shows the progress row (progress, or why it stopped).</summary>
    public bool ShowSyncProgress => _ringShown || _ringNote.Length > 0;
    public bool SyncRingIndeterminate => _ringValue is null;
    public double SyncRingValue => _ringValue ?? 0;
    public bool SyncRingDone => _ringDone;

    public string SyncButtonText =>
        _ringDone ? "Synced"
        : !_ringShown ? "Sync Garmin"
        : _ringValue is { } v ? Percent(v)
        : "Syncing…";

    /// <summary>"0.4 %" (a decimal under 10 %, so a long download visibly moves), "37 %".</summary>
    private static string Percent(double v) =>
        v < 0.1 ? $"{Math.Floor(v * 1000) / 10:0.0} %" : $"{Math.Floor(v * 100):0} %";

    private int _detailsDone, _detailsTotal;

    /// <summary>
    /// For the progress row in Settings → Garmin: "Downloading GPS tracks and power data: 41 of 1,779 (2.3 %)",
    /// or what the sync is doing, or "Done".
    /// </summary>
    public string SyncProgressText =>
        !_ringShown ? _ringNote
        : _ringDone ? "Done."
        : IsBusy ? (StatusText.Length > 0 ? StatusText : "Syncing…")
        : _detailsTotal > 0 ? $"Downloading GPS tracks and power data from Garmin: {_detailsDone:#,0} of {_detailsTotal:#,0} ({Percent((double)_detailsDone / _detailsTotal)})"
          + (StatusText.StartsWith("Garmin asked") ? ". " + StatusText : "…")
        : "Getting ready to download GPS tracks and power data…";

    /// <summary>Background download progress (from <see cref="FetchDetailsAsync"/>).</summary>
    private void DetailsProgress(int done, int total)
    {
        _detailsDone = done;
        _detailsTotal = total;
        if (!IsBusy) RingReport(total > 0 ? (double)done / total : null); // a sync started meanwhile has the ring
        this.RaisePropertyChanged(nameof(SyncProgressText));
    }

    /// <summary>While it's working: what it's doing ("Found 1,200 activities so far…", "Downloading ride details…").</summary>
    public string SyncButtonToolTip =>
        !_ringShown || _ringDone ? "Pull new activities (with TSS) from Garmin Connect" : SyncProgressText;

    /// <summary>A sync or import has started.</summary>
    private void RingStart()
    {
        _ringDoneTimer?.Stop();
        _ringShown = true;
        _ringDone = false;
        _ringValue = null;
        _ringNote = "";
        if (!Power.IsFetching) _detailsDone = _detailsTotal = 0;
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
        _detailsDone = _detailsTotal = 0;
        RingChanged();
    }

    private void RingChanged()
    {
        this.RaisePropertyChanged(nameof(ShowSyncRing));
        this.RaisePropertyChanged(nameof(ShowSyncProgress));
        this.RaisePropertyChanged(nameof(SyncRingIndeterminate));
        this.RaisePropertyChanged(nameof(SyncRingValue));
        this.RaisePropertyChanged(nameof(SyncRingDone));
        this.RaisePropertyChanged(nameof(SyncButtonText));
        this.RaisePropertyChanged(nameof(SyncButtonToolTip));
        this.RaisePropertyChanged(nameof(SyncProgressText));
    }
}
