using Tmds.DBus.Protocol;

namespace AcwrApp.Services.Secrets;

/// <summary>
/// Linux: the desktop's keyring through the freedesktop Secret Service on the session D-Bus (GNOME Keyring, KDE
/// Wallet, KeePassXC…). The keyring encrypts what it stores and is normally unlocked by signing in, so the app reads
/// the key at start without asking. If the keyring is locked, the desktop shows its own unlock prompt.
/// Items are findable with <c>secret-tool lookup application AcwrApp kind garmin-personal-api-key</c>.
/// </summary>
public sealed class SecretServiceVault : ISecretVault
{
    private const string Bus = "org.freedesktop.secrets";
    private const string ServicePath = "/org/freedesktop/secrets";
    private const string ServiceIface = "org.freedesktop.Secret.Service";
    private const string CollectionIface = "org.freedesktop.Secret.Collection";
    private const string ItemIface = "org.freedesktop.Secret.Item";
    private const string PromptIface = "org.freedesktop.Secret.Prompt";
    private const string NoPath = "/";

    private static readonly TimeSpan PromptTimeout = TimeSpan.FromMinutes(2);

    private readonly Dictionary<string, string> _attributes;
    private readonly string _label;

    public SecretServiceVault(string label, Dictionary<string, string> attributes)
    {
        _label = label;
        _attributes = attributes;
    }

    public string Name => "your login keyring";

    // ---- ISecretVault ----

    public async Task<string?> GetAsync()
    {
        await using var s = await Session.OpenAsync();
        if (s == null) return null;
        var (unlocked, locked) = await s.SearchAsync(_attributes);
        var items = unlocked.Count > 0 ? unlocked : locked.Count > 0 && await s.UnlockAsync(locked) ? locked : null;
        if (items == null || items.Count == 0) return null;
        var bytes = await s.GetSecretAsync(items[0]);
        return bytes == null ? null : System.Text.Encoding.UTF8.GetString(bytes);
    }

    public async Task<bool> SetAsync(string secret)
    {
        await using var s = await Session.OpenAsync();
        if (s == null) return false;
        var collection = await s.DefaultCollectionAsync();
        if (collection == null || !await s.UnlockAsync(new[] { collection })) return false;
        return await s.CreateItemAsync(collection, _label, _attributes, System.Text.Encoding.UTF8.GetBytes(secret));
    }

    public async Task DeleteAsync()
    {
        await using var s = await Session.OpenAsync();
        if (s == null) return;
        var (unlocked, locked) = await s.SearchAsync(_attributes);
        foreach (var item in unlocked.Concat(locked)) await s.DeleteAsync(item);
    }

    private delegate void BodyWriter(ref MessageWriter w);

    /// <summary>Builds a method call (MessageWriter is a ref struct, so this can't happen inside an async method).</summary>
    private static MessageBuffer Call(Connection c, string path, string iface, string member, string signature,
        BodyWriter? body = null)
    {
        var w = c.GetMessageWriter();
        try
        {
            w.WriteMethodCallHeader(destination: Bus, path: path, @interface: iface, member: member, signature: signature);
            body?.Invoke(ref w);
            return w.CreateMessage();
        }
        finally
        {
            w.Dispose();
        }
    }

    /// <summary>One connection and one Secret Service session (plain transport: it's the local bus).</summary>
    private sealed class Session : IAsyncDisposable
    {
        private readonly Connection _c;
        private readonly string _session;

        private Session(Connection c, string session)
        {
            _c = c;
            _session = session;
        }

        public static async Task<Session?> OpenAsync()
        {
            var address = Address.Session;
            if (string.IsNullOrEmpty(address)) return null;
            var c = new Connection(address);
            try
            {
                await c.ConnectAsync();
                var open = Call(c, ServicePath, ServiceIface, "OpenSession", "sv", (ref MessageWriter w) =>
                {
                    w.WriteString("plain");
                    w.WriteVariantString("");
                });
                var session = await c.CallMethodAsync(open, static (Message m, object? _) =>
                {
                    var r = m.GetBodyReader();
                    r.ReadVariantValue();
                    return r.ReadObjectPathAsString();
                }, null);
                return new Session(c, session);
            }
            catch
            {
                c.Dispose(); // no Secret Service running (e.g. a desktop without a keyring)
                return null;
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await _c.CallMethodAsync(Call(_c, _session, "org.freedesktop.Secret.Session", "Close", ""));
            }
            catch { /* closing anyway */ }
            _c.Dispose();
        }

        public Task<(List<string> Unlocked, List<string> Locked)> SearchAsync(Dictionary<string, string> attributes)
        {
            var msg = Call(_c, ServicePath, ServiceIface, "SearchItems", "a{ss}", (ref MessageWriter w) => WriteStringDict(ref w, attributes));
            return _c.CallMethodAsync(msg, static (Message m, object? _) =>
            {
                var r = m.GetBodyReader();
                return (r.ReadArrayOfObjectPath().Select(p => p.ToString()).ToList(),
                        r.ReadArrayOfObjectPath().Select(p => p.ToString()).ToList());
            }, null);
        }

        /// <summary>The default collection (usually "login"), or null if there's none.</summary>
        public async Task<string?> DefaultCollectionAsync()
        {
            var msg = Call(_c, ServicePath, ServiceIface, "ReadAlias", "s", (ref MessageWriter w) => w.WriteString("default"));
            var path = await _c.CallMethodAsync(msg,
                static (Message m, object? _) => m.GetBodyReader().ReadObjectPathAsString(), null);
            return path == NoPath ? null : path;
        }

        /// <summary>Unlocks the given collections or items, showing the keyring's prompt if needed.</summary>
        public async Task<bool> UnlockAsync(IReadOnlyList<string> objects)
        {
            var paths = objects.Select(o => new ObjectPath(o)).ToArray();
            var msg = Call(_c, ServicePath, ServiceIface, "Unlock", "ao", (ref MessageWriter w) => w.WriteArray(paths));
            var (unlocked, prompt) = await _c.CallMethodAsync(msg, static (Message m, object? _) =>
            {
                var r = m.GetBodyReader();
                return (r.ReadArrayOfObjectPath().Length, r.ReadObjectPathAsString());
            }, null);
            if (prompt == NoPath) return unlocked == objects.Count;
            return await PromptAsync(prompt);
        }

        public async Task<byte[]?> GetSecretAsync(string item)
        {
            var session = _session;
            var msg = Call(_c, item, ItemIface, "GetSecret", "o", (ref MessageWriter w) => w.WriteObjectPath(session));
            return await _c.CallMethodAsync(msg, static (Message m, object? _) =>
            {
                // (oayays): session, parameters, value, content type
                var r = m.GetBodyReader();
                r.AlignStruct();
                r.ReadObjectPath();
                r.ReadArrayOfByte();
                var value = r.ReadArrayOfByte();
                r.ReadString();
                return value;
            }, null);
        }

        public async Task<bool> CreateItemAsync(string collection, string label, Dictionary<string, string> attributes, byte[] secret)
        {
            var session = _session;
            var msg = Call(_c, collection, CollectionIface, "CreateItem", "a{sv}(oayays)b", (ref MessageWriter w) =>
            {
                var props = w.WriteDictionaryStart();
                w.WriteDictionaryEntryStart();
                w.WriteString(ItemIface + ".Label");
                w.WriteVariantString(label);
                w.WriteDictionaryEntryStart();
                w.WriteString(ItemIface + ".Attributes");
                w.WriteSignature("a{ss}"); // a variant holding a{ss}
                WriteStringDict(ref w, attributes);
                w.WriteDictionaryEnd(props);
                w.WriteStructureStart();
                w.WriteObjectPath(session);
                w.WriteArray(Array.Empty<byte>());
                w.WriteArray(secret);
                w.WriteString("text/plain; charset=utf8");
                w.WriteBool(true); // replace an existing item with the same attributes
            });
            var (item, prompt) = await _c.CallMethodAsync(msg, static (Message m, object? _) =>
            {
                var r = m.GetBodyReader();
                return (r.ReadObjectPathAsString(), r.ReadObjectPathAsString());
            }, null);
            return prompt == NoPath ? item != NoPath : await PromptAsync(prompt);
        }

        public async Task DeleteAsync(string item)
        {
            var prompt = await _c.CallMethodAsync(Call(_c, item, ItemIface, "Delete", ""),
                static (Message m, object? _) => m.GetBodyReader().ReadObjectPathAsString(), null);
            if (prompt != NoPath) await PromptAsync(prompt);
        }

        /// <summary>Shows the keyring's prompt and waits for the answer. True if it wasn't dismissed.</summary>
        private async Task<bool> PromptAsync(string prompt)
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var rule = new MatchRule { Type = MessageType.Signal, Interface = PromptIface, Path = prompt, Member = "Completed" };
            using var watch = await _c.AddMatchAsync(rule,
                static (Message m, object? _) => m.GetBodyReader().ReadBool(),
                (Exception? ex, bool dismissed, object? _, object? _) => done.TrySetResult(ex == null && !dismissed),
                readerState: null, handlerState: null, emitOnCapturedContext: false, ObserverFlags.None);
            await _c.CallMethodAsync(Call(_c, prompt, PromptIface, "Prompt", "s",
                (ref MessageWriter w) => w.WriteString(""))); // no parent window id
            var finished = await Task.WhenAny(done.Task, Task.Delay(PromptTimeout));
            return finished == done.Task && done.Task.Result;
        }

        private static void WriteStringDict(ref MessageWriter w, Dictionary<string, string> d)
        {
            var start = w.WriteDictionaryStart();
            foreach (var (k, v) in d)
            {
                w.WriteDictionaryEntryStart();
                w.WriteString(k);
                w.WriteString(v);
            }
            w.WriteDictionaryEnd(start);
        }
    }
}
