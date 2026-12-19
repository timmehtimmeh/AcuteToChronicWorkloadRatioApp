using System.Text.Json;

namespace AcwrApp.Core;

/// <summary>
/// Everything undo/redo puts back: all workouts (including planned rides and removed ones) and the settings that
/// change the numbers (FTP, the ratio method, counting short workouts as RPE 1, TSS from heart rate).
/// </summary>
public sealed class UndoSnapshot
{
    public List<Workout> Workouts { get; set; } = new();
    public int? Ftp { get; set; }
    public string? FtpSource { get; set; }
    public AcwrMethod Method { get; set; }
    public int AcuteDays { get; set; }
    public int ChronicDays { get; set; }
    public bool Uncoupled { get; set; }

    // Nullable: undo history saved before these existed leaves them as they are.
    public bool? ShortWorkoutRpeOn { get; set; }
    public int? ShortWorkoutMinutes { get; set; }
    public bool? EstimateMissingRpe { get; set; }
    public int? Lthr { get; set; }
    public HrTssMethod? HrTssMethod { get; set; }

    public static string Capture(WorkoutStore store, AppSettings settings) =>
        JsonSerializer.Serialize(new UndoSnapshot
        {
            Workouts = store.All.ToList(),
            Ftp = settings.Ftp,
            FtpSource = settings.FtpSource,
            Method = settings.Method,
            AcuteDays = settings.AcuteDays,
            ChronicDays = settings.ChronicDays,
            Uncoupled = settings.Uncoupled,
            ShortWorkoutRpeOn = settings.ShortWorkoutRpeOn,
            ShortWorkoutMinutes = settings.ShortWorkoutMinutes,
            EstimateMissingRpe = settings.EstimateMissingRpe,
            Lthr = settings.Lthr,
            HrTssMethod = settings.HrTssMethod,
        }, WorkoutStore.JsonOptions);

    /// <summary>
    /// Puts a snapshot back. Reminder counters are kept at their current values so undo never re-sends a
    /// notification that already went out.
    /// </summary>
    public static void Restore(string json, WorkoutStore store, AppSettings settings)
    {
        var snap = JsonSerializer.Deserialize<UndoSnapshot>(json, WorkoutStore.JsonOptions) ?? new UndoSnapshot();
        var sent = store.All.ToDictionary(w => w.Id, w => w.PlanRemindersSent);
        foreach (var w in snap.Workouts)
            if (sent.TryGetValue(w.Id, out var n)) w.PlanRemindersSent = Math.Max(n, w.PlanRemindersSent);
        store.ReplaceAll(snap.Workouts);

        settings.Ftp = snap.Ftp;
        settings.FtpSource = snap.FtpSource;
        settings.Method = snap.Method;
        settings.AcuteDays = snap.AcuteDays;
        settings.ChronicDays = snap.ChronicDays;
        settings.Uncoupled = snap.Uncoupled;
        if (snap.ShortWorkoutRpeOn is { } on) settings.ShortWorkoutRpeOn = on;
        if (snap.ShortWorkoutMinutes is { } m) settings.ShortWorkoutMinutes = m;
        if (snap.EstimateMissingRpe is { } est) settings.EstimateMissingRpe = est;
        if (snap.HrTssMethod is { } hm) { settings.HrTssMethod = hm; settings.Lthr = snap.Lthr; } // saved together
    }
}

/// <summary>
/// Undo/redo by snapshots. After each change, call <see cref="Commit"/> with the new state; the state from before
/// the change goes on the undo stack. Quick repeated edits to the same thing (typing in a box, clicking a spinner)
/// share one undo step.
/// </summary>
public sealed class UndoHistory
{
    public const int MaxSteps = 100;
    public static readonly TimeSpan CoalesceWindow = TimeSpan.FromSeconds(2);

    private sealed record Step(string Description, string State);

    private readonly LinkedList<Step> _undo = new();
    private readonly Stack<Step> _redo = new();
    private readonly Func<DateTime> _now;
    private string _current;
    private string? _lastKey;
    private DateTime _lastTime;

    public UndoHistory(string initialState, Func<DateTime>? now = null)
    {
        _current = initialState;
        _now = now ?? (() => DateTime.UtcNow);
    }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoDescription => _undo.Last?.Value.Description;
    public string? RedoDescription => _redo.Count > 0 ? _redo.Peek().Description : null;

    /// <summary>The state the app is in now, as far as the history knows.</summary>
    public string Current => _current;

    /// <summary>
    /// Records a change. <paramref name="coalesceKey"/>: changes with the same key within two seconds of each other
    /// merge into one step (null never merges). Returns false when nothing actually changed.
    /// </summary>
    public bool Commit(string newState, string description, string? coalesceKey = null)
    {
        if (newState == _current) return false;
        var now = _now();
        bool merge = coalesceKey != null && coalesceKey == _lastKey && now - _lastTime <= CoalesceWindow
                     && _undo.Count > 0 && _redo.Count == 0;
        if (!merge)
        {
            _undo.AddLast(new Step(description, _current));
            if (_undo.Count > MaxSteps) _undo.RemoveFirst();
        }
        else
        {
            // Same step, newest wording ("change FTP to 290 W" rather than the first click's 280 W).
            _undo.Last!.Value = _undo.Last.Value with { Description = description };
        }
        _redo.Clear();
        _current = newState;
        _lastKey = coalesceKey;
        _lastTime = now;
        return true;
    }

    /// <summary>Quietly accepts a change that shouldn't be its own undo step (e.g. a reminder counter).</summary>
    public void Accept(string newState) => _current = newState;

    /// <summary>The state to go back to, or null if there's nothing to undo.</summary>
    public (string State, string Description)? Undo()
    {
        if (_undo.Last is not { } node) return null;
        _undo.RemoveLast();
        _redo.Push(new Step(node.Value.Description, _current));
        _current = node.Value.State;
        _lastKey = null;
        return (node.Value.State, node.Value.Description);
    }

    /// <summary>The state to go forward to, or null if there's nothing to redo.</summary>
    public (string State, string Description)? Redo()
    {
        if (_redo.Count == 0) return null;
        var step = _redo.Pop();
        _undo.AddLast(new Step(step.Description, _current));
        _current = step.State;
        _lastKey = null;
        return (step.State, step.Description);
    }
}
