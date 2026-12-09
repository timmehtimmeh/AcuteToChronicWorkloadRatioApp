using System.Collections.Concurrent;
using Tmds.DBus.Protocol;

namespace AcwrApp.Services.Notifications;

/// <summary>
/// Linux: the freedesktop.org notification service on the session D-Bus (GNOME, KDE and most other desktops), with
/// action buttons. Buttons only work while the app is running, which is why it can stay in the tray.
/// </summary>
public sealed class FreedesktopNotifier : INotifier
{
    private const string Service = "org.freedesktop.Notifications";
    private const string ObjectPath = "/org/freedesktop/Notifications";
    private const string Interface = "org.freedesktop.Notifications";

    private readonly ConcurrentDictionary<uint, string> _tags = new();
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private Connection? _connection;
    private IDisposable? _actionWatch;
    private bool _failed;

    public bool SupportsActions => !_failed;

    public event Action<string, string>? Activated;

    private async Task<Connection?> ConnectAsync()
    {
        if (_connection != null || _failed) return _connection;
        await _connectLock.WaitAsync();
        try
        {
            if (_connection != null || _failed) return _connection;
            var address = Address.Session;
            if (string.IsNullOrEmpty(address)) { _failed = true; return null; }

            var c = new Connection(address);
            await c.ConnectAsync();
            var rule = new MatchRule
            {
                Type = MessageType.Signal,
                Interface = Interface,
                Path = ObjectPath,
                Member = "ActionInvoked",
            };
            _actionWatch = await c.AddMatchAsync(rule,
                static (Message m, object? _) =>
                {
                    var r = m.GetBodyReader();
                    return (Id: r.ReadUInt32(), Key: r.ReadString());
                },
                (Exception? ex, (uint Id, string Key) v, object? _, object? _) =>
                {
                    if (ex != null || !_tags.TryGetValue(v.Id, out var tag)) return;
                    Activated?.Invoke(tag, v.Key == "default" ? "" : v.Key);
                },
                readerState: null, handlerState: null, emitOnCapturedContext: false, ObserverFlags.None);
            _connection = c;
            return c;
        }
        catch
        {
            _failed = true;
            return null;
        }
        finally
        {
            _connectLock.Release();
        }
    }

    public async Task ShowAsync(string tag, string title, string body, IReadOnlyList<NotificationAction> actions)
    {
        var c = await ConnectAsync();
        if (c == null) return;
        try
        {
            // Actions are flat pairs: id, label. "default" is the click on the notification itself.
            var flat = new List<string> { "default", "Open" };
            foreach (var a in actions) { flat.Add(a.Id); flat.Add(a.Label); }

            MessageBuffer Create()
            {
                using var w = c.GetMessageWriter();
                w.WriteMethodCallHeader(destination: Service, path: ObjectPath, @interface: Interface,
                    member: "Notify", signature: "susssasa{sv}i");
                w.WriteString("Workload Ratio"); // app name
                w.WriteUInt32(0);                // replaces id
                w.WriteString("appointment-soon"); // icon from the desktop's icon theme
                w.WriteString(title);
                w.WriteString(body);
                w.WriteArray(flat.ToArray());
                var hints = w.WriteDictionaryStart();
                w.WriteDictionaryEnd(hints);
                w.WriteInt32(-1);                // server's default timeout
                return w.CreateMessage();
            }

            uint id = await c.CallMethodAsync(Create(), static (Message m, object? _) => m.GetBodyReader().ReadUInt32(), null);
            _tags[id] = tag;
        }
        catch
        {
            // No notification service running: the in-app reminder bar still shows the reminder.
        }
    }

    public void Dispose()
    {
        _actionWatch?.Dispose();
        _connection?.Dispose();
    }
}
