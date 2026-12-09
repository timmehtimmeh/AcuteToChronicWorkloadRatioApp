using System.Text.Json;

namespace AcwrApp.Core.Garmin;

/// <summary>Finds a cycling FTP in whatever JSON Garmin returns: the first <c>functionalThresholdPower</c> field, at any depth.</summary>
public static class GarminFtpParser
{
    public static int? Find(byte[] json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return Find(doc.RootElement, depth: 0);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static int? Find(string json) => Find(System.Text.Encoding.UTF8.GetBytes(json));

    private static int? Find(JsonElement e, int depth)
    {
        if (depth > 8) return null;
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var p in e.EnumerateObject())
                {
                    if (p.Name.Equals("functionalThresholdPower", StringComparison.OrdinalIgnoreCase) &&
                        p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetDouble(out var v))
                    {
                        int ftp = (int)Math.Round(v);
                        if (TssEstimator.IsValidFtp(ftp)) return ftp;
                    }
                }
                foreach (var p in e.EnumerateObject())
                    if (Find(p.Value, depth + 1) is { } inner) return inner;
                return null;
            case JsonValueKind.Array:
                foreach (var item in e.EnumerateArray())
                    if (Find(item, depth + 1) is { } inner) return inner;
                return null;
            default:
                return null;
        }
    }
}
