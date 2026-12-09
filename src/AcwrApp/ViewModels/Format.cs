using System.Globalization;

namespace AcwrApp.ViewModels;

internal static class Format
{
    /// <summary>3725 s → "1:02", 2700 s → "0:45".</summary>
    public static string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, Math.Round(seconds)));
        return $"{(int)t.TotalHours}:{t.Minutes:00}";
    }

    public static string Hours(double seconds) =>
        (seconds / 3600).ToString("0.0", CultureInfo.CurrentCulture) + " h";

    public static string Whole(double v) => Math.Round(v).ToString("#,0", CultureInfo.CurrentCulture);

    public static string Ratio(double? r) => r is { } v ? v.ToString("0.00", CultureInfo.CurrentCulture) : "–";

    public static string Rpe(int rpe) => rpe switch
    {
        1 => "Very easy",
        2 => "Easy",
        3 => "Moderate",
        4 => "Somewhat hard",
        5 => "Hard",
        6 => "Hard+",
        7 => "Very hard",
        8 => "Very hard+",
        9 => "Near maximal",
        10 => "Maximal",
        _ => "",
    };
}
