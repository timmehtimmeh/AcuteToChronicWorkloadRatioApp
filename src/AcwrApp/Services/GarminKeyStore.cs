using System.Security.Cryptography;
using System.Text;
using AcwrApp.Core.Garmin;
using AcwrApp.Services.Secrets;

namespace AcwrApp.Services;

/// <summary>
/// Keeps your Garmin Personal API key encrypted by the operating system, and reads it back when the app starts:
/// <list type="bullet">
/// <item>Windows: <c>garmin-api-key.dat</c> in the data folder, encrypted with DPAPI for your Windows account.</item>
/// <item>macOS: your login Keychain.</item>
/// <item>Linux: your desktop keyring (GNOME Keyring, KDE Wallet… through the Secret Service).</item>
/// </list>
/// Where there's no keyring (a Linux desktop without one), it falls back to <c>garmin-api-key.dat</c> readable only by
/// you. A key saved that way by an earlier version moves into the keyring the next time the app starts. If nothing is
/// saved, the <c>GARMIN_PERSONAL_API_KEY</c> environment variable is used.
/// </summary>
public static class GarminKeyStore
{
    public const string EnvVar = "GARMIN_PERSONAL_API_KEY";

    private const string DpapiPrefix = "dpapi1:";
    private const string PlainPrefix = "plain1:";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("AcwrApp.GarminApiKey");
    private static readonly TimeSpan VaultTimeout = TimeSpan.FromMinutes(2.5); // the keyring may show an unlock prompt

    private static readonly object Gate = new();
    private static ISecretVault? _vault;
    private static bool _vaultMade, _loaded;
    private static string? _saved;
    private static string _where = "";

    private static string FilePath => AppPaths.GarminKeyFile;

    /// <summary>The OS keyring to use, or null (Windows uses DPAPI instead).</summary>
    private static ISecretVault? Vault
    {
        get
        {
            if (_vaultMade) return _vault;
            _vaultMade = true;
            if (Environment.GetEnvironmentVariable("ACWRAPP_NO_KEYRING") == "1") return null; // tests and troubleshooting
            if (OperatingSystem.IsMacOS()) _vault = new MacKeychainVault("Workload Ratio", "Garmin Personal API key");
            else if (OperatingSystem.IsLinux())
                _vault = new SecretServiceVault("Workload Ratio: Garmin Personal API key", new()
                {
                    ["application"] = "AcwrApp",
                    ["kind"] = "garmin-personal-api-key",
                });
            return _vault;
        }
    }

    /// <summary>The saved key, else the environment variable, else null.</summary>
    public static string? Load()
    {
        EnsureLoaded();
        return _saved ?? FromEnvironment();
    }

    public static bool HasSavedKey
    {
        get
        {
            EnsureLoaded();
            return _saved != null;
        }
    }

    /// <summary>Where the saved key is ("in your login keyring"), or empty if none is saved.</summary>
    public static string WhereSaved
    {
        get
        {
            EnsureLoaded();
            return _saved == null ? "" : _where;
        }
    }

    public static bool Save(string key)
    {
        lock (Gate)
        {
            _loaded = true;
            if (!OperatingSystem.IsWindows() && Vault is { } vault && StoreInVault(vault, key))
            {
                DeleteFile();
                (_saved, _where) = (key, "in " + vault.Name);
                return true;
            }
            if (!WriteFile(key)) return false;
            (_saved, _where) = (key, OperatingSystem.IsWindows()
                ? "encrypted for your Windows account"
                : "in a file only your account can read (no keyring was found)");
            return true;
        }
    }

    public static void Clear()
    {
        lock (Gate)
        {
            if (!OperatingSystem.IsWindows() && Vault is { } vault) Run(vault.DeleteAsync);
            DeleteFile();
            (_saved, _where, _loaded) = (null, "", true);
        }
    }

    private static void EnsureLoaded()
    {
        lock (Gate)
        {
            if (_loaded) return;
            _loaded = true;
            (_saved, _where) = LoadSaved();
        }
    }

    private static (string? Key, string Where) LoadSaved()
    {
        if (OperatingSystem.IsWindows())
            return ReadFile() is { } k ? (k, "encrypted for your Windows account") : (null, "");

        var vault = Vault;
        if (vault != null && Run(vault.GetAsync) is { Length: > 0 } fromVault) return (fromVault, "in " + vault.Name);

        if (ReadFile() is not { } fromFile) return (null, "");
        // Saved as a file by an earlier version (or when there was no keyring): move it into the keyring now.
        if (vault != null && StoreInVault(vault, fromFile))
        {
            DeleteFile();
            return (fromFile, "in " + vault.Name);
        }
        return (fromFile, "in a file only your account can read (no keyring was found)");
    }

    /// <summary>Stores and reads back, so the file is only deleted once the keyring really has the key.</summary>
    private static bool StoreInVault(ISecretVault vault, string key) =>
        Run(() => vault.SetAsync(key)) && Run(vault.GetAsync) == key;

    private static T? Run<T>(Func<Task<T>> f)
    {
        try
        {
            var t = Task.Run(f);
            return t.Wait(VaultTimeout) ? t.Result : default;
        }
        catch
        {
            return default;
        }
    }

    private static void Run(Func<Task> f)
    {
        try { Task.Run(f).Wait(VaultTimeout); }
        catch { /* best effort */ }
    }

    // ---- The file (Windows, and the no-keyring fallback) ----

    private static bool WriteFile(string key)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var content = OperatingSystem.IsWindows()
                ? DpapiPrefix + Convert.ToBase64String(
                    ProtectedData.Protect(Encoding.UTF8.GetBytes(key), Entropy, DataProtectionScope.CurrentUser))
                : PlainPrefix + key;

            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, content);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(tmp, FilePath, overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string? ReadFile()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            var text = File.ReadAllText(FilePath).Trim();
            if (text.StartsWith(DpapiPrefix, StringComparison.Ordinal) && OperatingSystem.IsWindows())
            {
                var plain = ProtectedData.Unprotect(
                    Convert.FromBase64String(text[DpapiPrefix.Length..]), Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plain);
            }
            if (text.StartsWith(PlainPrefix, StringComparison.Ordinal))
                return text[PlainPrefix.Length..];
        }
        catch
        {
            // Unreadable (e.g. copied from another Windows account): treat as "no key saved".
        }
        return null;
    }

    private static void DeleteFile()
    {
        try { File.Delete(FilePath); }
        catch { /* best effort */ }
    }

    private static string? FromEnvironment() =>
        GarminKey.TryNormalize(Environment.GetEnvironmentVariable(EnvVar), out var key) ? key : null;
}
