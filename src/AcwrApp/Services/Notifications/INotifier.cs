namespace AcwrApp.Services.Notifications;

/// <summary>A button on a notification. <see cref="Id"/> comes back in <see cref="INotifier.Activated"/>.</summary>
public sealed record NotificationAction(string Id, string Label);

/// <summary>Shows OS notifications and reports which button (if any) was pressed.</summary>
public interface INotifier : IDisposable
{
    /// <summary>False when the OS notification can't carry buttons (macOS); the app then shows them in its own window.</summary>
    bool SupportsActions { get; }

    /// <param name="tag">Identifies what the notification is about; comes back in <see cref="Activated"/>.</param>
    Task ShowAsync(string tag, string title, string body, IReadOnlyList<NotificationAction> actions);

    /// <summary>
    /// Raised (on any thread) when a notification button is pressed, with the tag and the action ID, or with an empty
    /// action ID when the notification itself was clicked.
    /// </summary>
    event Action<string, string>? Activated;
}

public static class Notifier
{
    /// <summary>The best notifier for this OS. Never throws; falls back to one that does nothing.</summary>
    public static INotifier Create()
    {
        try
        {
#if WINDOWS_TOAST
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return new WindowsToastNotifier();
#endif
            if (OperatingSystem.IsLinux()) return new FreedesktopNotifier();
            if (OperatingSystem.IsMacOS()) return new MacNotifier();
        }
        catch
        {
            // fall through
        }
        return new NullNotifier();
    }
}

/// <summary>Used where notifications aren't available; the in-app reminder bar still works.</summary>
public sealed class NullNotifier : INotifier
{
    public bool SupportsActions => false;
    public Task ShowAsync(string tag, string title, string body, IReadOnlyList<NotificationAction> actions) => Task.CompletedTask;
#pragma warning disable CS0067 // never raised
    public event Action<string, string>? Activated;
#pragma warning restore CS0067
    public void Dispose() { }
}
