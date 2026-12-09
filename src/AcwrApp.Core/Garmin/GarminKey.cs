using System.Text.Json;

namespace AcwrApp.Core.Garmin;

public static class GarminKey
{
    /// <summary>
    /// Trims a pasted API key and rejects anything that couldn't be one (empty, or containing whitespace or
    /// control characters, which would also be unsafe to put in an HTTP header).
    /// </summary>
    public static bool TryNormalize(string? text, out string key)
    {
        key = (text ?? "").Trim();
        return key.Length is >= 8 and <= 512 && key.All(c => c > ' ' && c < 127);
    }

    /// <summary>
    /// Reads the expiry (<c>exp</c>, seconds since 1970) from a JWT without verifying it; we only need to know
    /// when to ask Garmin for a fresh one.
    /// </summary>
    public static bool TryGetJwtExpiry(string jwt, out DateTimeOffset expiry)
    {
        expiry = default;
        try
        {
            var parts = jwt.Split('.');
            if (parts.Length < 2) return false;
            var b64 = parts[1].Replace('-', '+').Replace('_', '/');
            b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
            using var doc = JsonDocument.Parse(Convert.FromBase64String(b64));
            if (!doc.RootElement.TryGetProperty("exp", out var exp) || !exp.TryGetInt64(out var seconds)) return false;
            expiry = DateTimeOffset.FromUnixTimeSeconds(seconds);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or ArgumentOutOfRangeException)
        {
            return false;
        }
    }
}
