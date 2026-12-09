using System.Diagnostics;

namespace AcwrApp.Services.Notifications;

/// <summary>
/// macOS: a Notification Center banner through <c>osascript</c>. Banners shown this way can't carry buttons, and an
/// unsigned app can't use the native notification API, so the "I did it" / "Skip" buttons appear in the app's own
/// reminder bar instead.
/// </summary>
public sealed class MacNotifier : INotifier
{
    public bool SupportsActions => false;

#pragma warning disable CS0067 // never raised: banners from osascript can't report clicks
    public event Action<string, string>? Activated;
#pragma warning restore CS0067

    public async Task ShowAsync(string tag, string title, string body, IReadOnlyList<NotificationAction> actions)
    {
        static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        var script = $"display notification {Quote(body)} with title {Quote(title)}";
        try
        {
            var psi = new ProcessStartInfo("osascript") { UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add("-e");
            psi.ArgumentList.Add(script);
            using var p = Process.Start(psi);
            if (p != null) await p.WaitForExitAsync();
        }
        catch
        {
            // Notifications are best effort.
        }
    }

    public void Dispose() { }
}
