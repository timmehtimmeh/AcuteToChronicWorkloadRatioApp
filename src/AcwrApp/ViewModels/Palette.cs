using AcwrApp.Core;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace AcwrApp.ViewModels;

/// <summary>
/// Colours used from view models; they match the brushes in App.axaml. Theme-dependent ones switch with
/// <see cref="IsDark"/>, which the app keeps in step with the system's light/dark setting.
/// </summary>
public static class Palette
{
    /// <summary>True while the dark theme is showing.</summary>
    public static bool IsDark { get; set; }

    private static IBrush B(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));

    public static readonly IBrush ZoneLow = new ImmutableSolidColorBrush(Color.Parse("#4C7FE0"));
    public static readonly IBrush ZoneOptimal = new ImmutableSolidColorBrush(Color.Parse("#2F9E55"));
    public static readonly IBrush ZoneHigh = new ImmutableSolidColorBrush(Color.Parse("#E08A12"));
    public static readonly IBrush ZoneVeryHigh = new ImmutableSolidColorBrush(Color.Parse("#D93A3F"));
    public static readonly IBrush ZoneNone = new ImmutableSolidColorBrush(Color.Parse("#B8BDC4"));

    public static Color RpeSeries => IsDark ? Color.Parse("#A78BFA") : Color.Parse("#7C3AED");
    public static Color TssSeries => IsDark ? Color.Parse("#38BDF8") : Color.Parse("#0284C7");

    private static readonly IBrush CyclingLight = B("#E0ECFF"), CyclingDark = B("#22344F");
    private static readonly IBrush RunningLight = B("#FFEBD6"), RunningDark = B("#4A3220");
    private static readonly IBrush StrengthLight = B("#EEE4FF"), StrengthDark = B("#36294F");
    private static readonly IBrush OtherLight = B("#ECEEF1"), OtherDark = B("#2E3238");
    private static readonly IBrush CardLight = B("#FFFFFF"), CardDark = B("#212429");
    private static readonly IBrush MutedLight = B("#6B7280"), MutedDark = B("#9CA3AF");

    public static IBrush Cycling => IsDark ? CyclingDark : CyclingLight;
    public static IBrush Running => IsDark ? RunningDark : RunningLight;
    public static IBrush Strength => IsDark ? StrengthDark : StrengthLight;
    public static IBrush Other => IsDark ? OtherDark : OtherLight;

    /// <summary>Card background: planned-ride chips and outlined (projected) pills.</summary>
    public static IBrush Card => IsDark ? CardDark : CardLight;
    public static readonly IBrush PlannedBorder = B("#94A3B8");

    public static readonly IBrush Warning = B("#C2680A");
    public static IBrush Muted => IsDark ? MutedDark : MutedLight;

    public static IBrush For(AcwrZone zone) => zone switch
    {
        AcwrZone.Low => ZoneLow,
        AcwrZone.Optimal => ZoneOptimal,
        AcwrZone.High => ZoneHigh,
        AcwrZone.VeryHigh => ZoneVeryHigh,
        _ => ZoneNone,
    };

    public static string Describe(AcwrZone zone) => zone switch
    {
        AcwrZone.Low => "Below 0.8: lighter than you're used to",
        AcwrZone.Optimal => "0.8–1.3: in the sweet spot",
        AcwrZone.High => "1.3–1.5: ramping up fast",
        AcwrZone.VeryHigh => "Above 1.5: load spike",
        _ => "",
    };

    /// <summary>Chip colour by sport family.</summary>
    public static IBrush ForType(string typeKey)
    {
        var k = typeKey.ToLowerInvariant();
        if (k.Contains("cycl") || k.Contains("bik") || k.Contains("ride") || k.Contains("spin")) return Cycling;
        if (k.Contains("run") || k.Contains("walk") || k.Contains("hik")) return Running;
        if (k.Contains("strength") || k.Contains("gym") || k.Contains("weight")) return Strength;
        return Other;
    }

    /// <summary>RPE button colours, green (easy) through red (maximal).</summary>
    public static IBrush ForRpe(int rpe)
    {
        string[] colors =
        {
            "#4CAF50", "#66BB6A", "#9CCC65", "#C0CA33", "#FDD835",
            "#FFB300", "#FB8C00", "#F4511E", "#E53935", "#B71C1C",
        };
        return new ImmutableSolidColorBrush(Color.Parse(colors[Math.Clamp(rpe, 1, 10) - 1]));
    }
}
