using System.Reactive;
using AcwrApp.Core;
using ReactiveUI;

namespace AcwrApp.ViewModels;

/// <summary>Undo / redo (Ctrl+Z, Ctrl+Y) for everything you change: workouts, plans, FTP and ratio settings.</summary>
public sealed partial class MainWindowViewModel
{
    private UndoHistory? _history;
    private bool _holdCheckpoints; // during a sync, so the FTP refresh inside it doesn't become its own step

    public ReactiveCommand<Unit, Unit> UndoCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> RedoCommand { get; private set; } = null!;

    public bool CanUndo => _history?.CanUndo == true;
    public bool CanRedo => _history?.CanRedo == true;

    // The shortcuts as this computer writes them (there are no buttons; the status bar says what each did).
    private static string UndoKeys => OperatingSystem.IsMacOS() ? "⌘Z" : "Ctrl+Z";
    private static string RedoKeys => OperatingSystem.IsMacOS() ? "⌘⇧Z" : "Ctrl+Y";

    public string UndoToolTip => _history?.UndoDescription is { } d ? $"Undo: {d} (Ctrl+Z)" : "Nothing to undo";
    public string RedoToolTip => _history?.RedoDescription is { } d ? $"Redo: {d} (Ctrl+Y)" : "Nothing to redo";

    private void InitUndo()
    {
        _history = new UndoHistory(Snapshot());
        UndoCommand = ReactiveCommand.Create(Undo, this.WhenAnyValue(x => x.CanUndo));
        RedoCommand = ReactiveCommand.Create(Redo, this.WhenAnyValue(x => x.CanRedo));
    }

    private string Snapshot() => UndoSnapshot.Capture(_store, _settings);

    /// <summary>Records a change you made as one undo step (quick repeats with the same key merge).</summary>
    internal void Checkpoint(string description, string? coalesceKey = null)
    {
        if (_history == null || _holdCheckpoints) return;
        if (_history.Commit(Snapshot(), description, coalesceKey)) RaiseUndoState();
    }

    /// <summary>Takes in a change that shouldn't be undoable on its own (reminder bookkeeping).</summary>
    private void AcceptWithoutUndo() => _history?.Accept(Snapshot());

    public void Undo()
    {
        if (_history?.Undo() is not { } step) return;
        Restore(step.State);
        StatusText = $"Undid: {step.Description}. {RedoKeys} redoes it.";
    }

    public void Redo()
    {
        if (_history?.Redo() is not { } step) return;
        Restore(step.State);
        StatusText = $"Redid: {step.Description}. {UndoKeys} undoes it again.";
    }

    private void Restore(string state)
    {
        UndoSnapshot.Restore(state, _store, _settings);
        TssEstimator.Apply(_store.All, _settings.Ftp, HrTss);
        SaveNow();
        SaveSettings();
        foreach (var name in new[] { nameof(Ftp), nameof(FtpStatus), nameof(MethodIndex), nameof(IsRolling),
                     nameof(AcuteDays), nameof(ChronicDays), nameof(Uncoupled), nameof(MethodDescription),
                     nameof(ShortWorkoutRpeOn), nameof(ShortWorkoutMinutes), nameof(ShortWorkoutSummary),
                     nameof(Lthr), nameof(HrTss), nameof(HrTssMethodIndex), nameof(HrTssSummary),
                     nameof(EstimateMissingRpe), nameof(MissingRpeSummary) })
            this.RaisePropertyChanged(name);
        RefreshAllDays();
        Recompute();
        Select(_selectedDate);
        RefreshReminderBar();
        if (Plan.HasSuggestion) Plan.Suggest();
        RaiseUndoState();
    }

    private void RaiseUndoState()
    {
        this.RaisePropertyChanged(nameof(CanUndo));
        this.RaisePropertyChanged(nameof(CanRedo));
        this.RaisePropertyChanged(nameof(UndoToolTip));
        this.RaisePropertyChanged(nameof(RedoToolTip));
    }

    /// <summary>"Set RPE on Track intervals" etc.</summary>
    private static (string Description, string? Key) Describe(WorkoutViewModel vm)
    {
        var name = vm.Model.Name.Length > 0 ? vm.Model.Name : vm.Model.TypeLabel;
        var id = vm.Model.Id;
        return vm.LastChange switch
        {
            "rpe" => ($"set RPE on {name}", null),
            "tss" => ($"change TSS on {name}", id + ":tss"),
            "notes" => ($"edit notes on {name}", id + ":notes"),
            "name" => ($"rename {name}", id + ":name"),
            "duration" => ($"change duration of {name}", id + ":duration"),
            "remove" => ($"remove {name}", null),
            _ => ($"edit {name}", id),
        };
    }
}
