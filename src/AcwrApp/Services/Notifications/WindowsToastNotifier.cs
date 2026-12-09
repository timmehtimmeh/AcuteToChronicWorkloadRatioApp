#if WINDOWS_TOAST
using Microsoft.Toolkit.Uwp.Notifications;

namespace AcwrApp.Services.Notifications;

/// <summary>
/// Windows 10/11: toast notifications with buttons. Pressing a button while the app is closed starts it, and the
/// press is delivered once the app subscribes.
/// </summary>
public sealed class WindowsToastNotifier : INotifier
{
    public WindowsToastNotifier()
    {
        ToastNotificationManagerCompat.OnActivated += OnActivated;
    }

    public bool SupportsActions => true;

    public event Action<string, string>? Activated;

    private void OnActivated(ToastNotificationActivatedEventArgsCompat e)
    {
        var args = ToastArguments.Parse(e.Argument);
        args.TryGetValue("tag", out string? tag);
        args.TryGetValue("action", out string? action);
        if (!string.IsNullOrEmpty(tag)) Activated?.Invoke(tag, action ?? "");
    }

    public Task ShowAsync(string tag, string title, string body, IReadOnlyList<NotificationAction> actions)
    {
        var builder = new ToastContentBuilder()
            .AddArgument("tag", tag)
            .AddText(title)
            .AddText(body);
        foreach (var a in actions)
        {
            builder.AddButton(new ToastButton()
                .SetContent(a.Label)
                .AddArgument("tag", tag)
                .AddArgument("action", a.Id));
        }
        builder.Show(t => t.Tag = tag.Length > 64 ? tag[..64] : tag);
        return Task.CompletedTask;
    }

    /// <summary>Removes the app's notification registration (called when the app is uninstalled).</summary>
    public static void Uninstall()
    {
        try { ToastNotificationManagerCompat.Uninstall(); }
        catch { /* best effort */ }
    }

    public void Dispose() => ToastNotificationManagerCompat.OnActivated -= OnActivated;
}
#endif
