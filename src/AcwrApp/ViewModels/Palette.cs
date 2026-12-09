using AcwrApp.Core;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace AcwrApp.ViewModels;

/// <summary>Colours used from view models and the chart; they match the brushes in App.axaml.</summary>
public static class Palette
{
    public static readonly IBrush ZoneLow = new ImmutableSolidColorBrush(Color.Parse("#4C7FE0"));
    public static readonly IBrush ZoneOptimal = new ImmutableSolidColorBrush(Color.Parse("#2F9E55"));
    public static readonly IBrush ZoneHigh = new ImmutableSolidColorBrush(Color.Parse("#E08A12"));
    public static readonly IBrush ZoneVeryHigh = new ImmutableSolidColorBrush(Color.Parse("#D93A3F"));
    public static readonly IBrush ZoneNone = new ImmutableSolidColorBrush(Color.Parse("#B8BDC4"));

    public static readonly Color RpeSeries = Color.Parse("#7C3AED");
    public static readonly Color TssSeries = Color.Parse("#0284C7");

    public static readonly IBrush Cycling = new ImmutableSolidColorBrush(Color.Parse("#E0ECFF"));
    public static readonly IBrush Running = new ImmutableSolidColorBrush(Color.Parse("#FFEBD6"));
    public static readonly IBrush Strength = new ImmutableSolidColorBrush(Color.Parse("#EEE4FF"));
    public static readonly IBrush Other = new ImmutableSolidColorBrush(Color.Parse("#ECEEF1"));

    public static readonly IBrush Warning = new ImmutableSolidColorBrush(Color.Parse("#B45309"));
    public static readonly IBrush Text = new ImmutableSolidColorBrush(Color.Parse("#1F2937"));
    public static readonly IBrush Muted = new ImmutableSolidColorBrush(Color.Parse("#6B7280"));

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
