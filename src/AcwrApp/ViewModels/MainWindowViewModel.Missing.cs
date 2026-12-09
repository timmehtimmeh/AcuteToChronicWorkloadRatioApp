using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive;
using AcwrApp.Core;
using ReactiveUI;

namespace AcwrApp.ViewModels;

/// <summary>One workout in the "missing data" bar: clicking it opens its day.</summary>
public sealed class MissingWorkoutItem
{
    public MissingWorkoutItem(Workout w, Action<DateOnly> open)
    {
        Date = w.Date;
        Text = $"{w.Date.ToString("ddd MMM d", CultureInfo.CurrentCulture)} · {(w.Name.Length > 0 ? w.Name : w.TypeLabel)}";
        OpenCommand = ReactiveCommand.Create(() => open(Date));
    }

    public DateOnly Date { get; }
    public string Text { get; }
    public ReactiveCommand<Unit, Unit> OpenCommand { get; }
}

/// <summary>The bar's heading ("25 workouts from … have no RPE:").</summary>
public sealed record MissingBarTitle(string Text);

/// <summary>The bar's Stop highlighting button.</summary>
public sealed record MissingBarStop(ReactiveCommand<Unit, Unit> Command);

/// <summary>
/// "Show them" on a ratio card's missing-data warning: highlights the workouts with no RPE (or no TSS) in the chronic
/// window, on the calendar and in the day panel, and lists them in a bar above the calendar. The window is the one the
/// warning was about, so it doesn't move while you click through the days filling them in; filled-in workouts drop off.
/// </summary>
public partial class MainWindowViewModel
{
    private LoadMetric? _highlightMetric;
    private DateOnly _highlightAnchor;
    private HashSet<DateOnly> _highlightDays = new();
    private HashSet<string> _highlightIds = new();

    public ObservableCollection<MissingWorkoutItem> MissingItems { get; } = new();

    /// <summary>What the bar shows, in order: its title, the workouts, then the Stop highlighting button.</summary>
    public ObservableCollection<object> MissingBarEntries { get; } = new();

    public bool IsHighlightingMissing => _highlightMetric is not null;

    public string MissingBarText { get; private set; } = "";

    public ReactiveCommand<Unit, Unit>? StopHighlightingCommand { get; private set; }

    private string MissingWhat => _highlightMetric == LoadMetric.Tss ? "TSS" : "RPE";

    private string MissingTagText => _highlightMetric is null ? "" : "No " + MissingWhat;

    /// <summary>Turns the highlight for <paramref name="metric"/> on (for the selected day's window) or off.</summary>
    public void ToggleMissingHighlight(LoadMetric metric)
    {
        if (_highlightMetric == metric) StopHighlightingMissing();
        else
        {
            _highlightMetric = metric;
            _highlightAnchor = _selectedDate;
            UpdateMissingHighlight();
            // Open the selected day's missing cards so the boxes to fill in are right there.
            foreach (var card in SelectedWorkouts.Where(c => c.IsMissingHighlighted)) card.IsExpanded = true;
        }
    }

    public void StopHighlightingMissing()
    {
        _highlightMetric = null;
        UpdateMissingHighlight();
    }

    /// <summary>Recomputes what's highlighted (after any change to the data) and updates the calendar, cards and bar.</summary>
    private void UpdateMissingHighlight()
    {
        StopHighlightingCommand ??= ReactiveCommand.Create(StopHighlightingMissing);
        List<Workout> missing = _highlightMetric is { } metric
            ? AcwrCalculator.MissingWorkouts(_store.Live, metric, _highlightAnchor, _settings.ChronicDays)
            : new();
        if (_highlightMetric != null && missing.Count == 0)
        {
            // Everything's filled in: nothing left to highlight, so stop (closes the bar, clears the outlines and
            // tags, and the ratio card's button goes back to "Show them").
            var what = MissingWhat;
            var from = _highlightAnchor.AddDays(-_settings.ChronicDays + 1).ToString("MMM d", CultureInfo.CurrentCulture);
            var to = _highlightAnchor.ToString("MMM d", CultureInfo.CurrentCulture);
            _highlightMetric = null;
            StatusText = $"Every workout from {from} – {to} has its {what} now.";
            missing = new();
        }
        _highlightDays = missing.Select(w => w.Date).ToHashSet();
        _highlightIds = missing.Select(w => w.Id).ToHashSet();

        MissingItems.Clear();
        foreach (var w in missing) MissingItems.Add(new MissingWorkoutItem(w, OpenMissingDay));
        string range = _highlightMetric is null ? "" :
            $"{_highlightAnchor.AddDays(-_settings.ChronicDays + 1).ToString("MMM d", CultureInfo.CurrentCulture)} – " +
            _highlightAnchor.ToString("MMM d", CultureInfo.CurrentCulture);
        MissingBarText = _highlightMetric is null ? ""
            : missing.Count == 0 ? $"Every workout from {range} has its {MissingWhat} now."
            : missing.Count == 1 ? $"1 workout from {range} has no {MissingWhat}:"
            : $"{missing.Count} workouts from {range} have no {MissingWhat}:";

        MissingBarEntries.Clear();
        if (_highlightMetric is not null)
        {
            MissingBarEntries.Add(new MissingBarTitle(MissingBarText));
            foreach (var item in MissingItems) MissingBarEntries.Add(item);
            MissingBarEntries.Add(new MissingBarStop(StopHighlightingCommand));
        }

        var tag = MissingTagText;
        foreach (var c in _cells) c.MissingTag = _highlightDays.Contains(c.Date) ? tag : "";
        foreach (var card in SelectedWorkouts) card.MissingTag = _highlightIds.Contains(card.Model.Id) ? tag : "";
        RpeSummary.IsHighlighting = _highlightMetric == LoadMetric.SessionRpe;
        TssSummary.IsHighlighting = _highlightMetric == LoadMetric.Tss;
        this.RaisePropertyChanged(nameof(IsHighlightingMissing));
        this.RaisePropertyChanged(nameof(MissingBarText));
    }

    private void OpenMissingDay(DateOnly date)
    {
        if (date < GridStart || date > GridEnd) ShowMonth(date);
        Select(date);
        RightTabIndex = 0;
        foreach (var card in SelectedWorkouts.Where(c => c.IsMissingHighlighted)) card.IsExpanded = true;
    }

    private string MissingTagFor(DateOnly date) => _highlightDays.Contains(date) ? MissingTagText : "";
    private string MissingTagFor(Workout w) => _highlightIds.Contains(w.Id) ? MissingTagText : "";
}
