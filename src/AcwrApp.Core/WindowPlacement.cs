using System.Text.Json;

namespace AcwrApp.Core;

/// <summary>
/// Where the main window was, kept across a restart to install an update: whether it was open, its position (in
/// screen pixels; null when it was minimized), its size and whether it was maximized. Written just before the restart
/// and taken (read and deleted) by the new version as it starts.
/// </summary>
public sealed record WindowPlacement(bool Open, int? X, int? Y, double Width, double Height, bool Maximized, DateTime SavedUtc)
{
    /// <summary>An older file is left over from a restart that didn't happen: ignore it.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(10);

    public void Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>The placement saved before a restart, if it's recent; the file is deleted either way.</summary>
    public static WindowPlacement? Take(string path, DateTime nowUtc)
    {
        if (!File.Exists(path)) return null;
        WindowPlacement? p = null;
        try { p = JsonSerializer.Deserialize<WindowPlacement>(File.ReadAllText(path)); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        if (p is null || nowUtc - p.SavedUtc > MaxAge || nowUtc < p.SavedUtc - TimeSpan.FromMinutes(1)) return null;
        if (!(p.Width > 0 && p.Height > 0)) return null;
        return p;
    }
}
