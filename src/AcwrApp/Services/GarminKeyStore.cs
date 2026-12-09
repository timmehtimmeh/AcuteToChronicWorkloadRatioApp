using System.Security.Cryptography;
using System.Text;
using AcwrApp.Core.Garmin;

namespace AcwrApp.Services;

/// <summary>
/// Keeps your Garmin Personal API key in <c>garmin-api-key.dat</c> in the app's data folder, apart from the settings.
/// On Windows the key is encrypted with DPAPI so only your Windows account can read it. Elsewhere it's stored as
/// text readable only by you. If nothing is saved, the <c>GARMIN_PERSONAL_API_KEY</c> environment variable is used.
/// </summary>
public static class GarminKeyStore
{
    public const string EnvVar = "GARMIN_PERSONAL_API_KEY";

    private const string DpapiPrefix = "dpapi1:";
    private const string PlainPrefix = "plain1:";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("AcwrApp.GarminApiKey");

    private static string FilePath => AppPaths.GarminKeyFile;

    /// <summary>The saved key, else the environment variable, else null.</summary>
    public static string? Load() => LoadSaved() ?? FromEnvironment();

    public static bool HasSavedKey => LoadSaved() != null;

    public static bool Save(string key)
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

    public static void Clear()
    {
        try { File.Delete(FilePath); }
        catch { /* best effort */ }
    }

    private static string? LoadSaved()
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

    private static string? FromEnvironment() =>
        GarminKey.TryNormalize(Environment.GetEnvironmentVariable(EnvVar), out var key) ? key : null;
}
