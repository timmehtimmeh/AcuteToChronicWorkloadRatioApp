using System.Globalization;
using AcwrApp.Core;
using AcwrApp.Services.Maps;
using ReactiveUI;

namespace AcwrApp.ViewModels;

/// <summary>
/// One ride's GPS track on a map, in the main window's Map view; the rides you've done around it can be shown
/// faintly behind it.
/// </summary>
public sealed class RideMapViewModel : ReactiveObject
{
    private int _styleIndex;
    private bool _showOthers = true;
    private IReadOnlyList<IReadOnlyList<GeoPoint>>? _otherTracks;

    public RideMapViewModel(Workout ride, IReadOnlyList<GeoPoint> track, TileCache tiles, MapStyle style)
    {
        Ride = ride;
        Tracks = new[] { track };
        Tiles = tiles;
        _styleIndex = Array.IndexOf(Styles, style) is var i and >= 0 ? i : 0;

        Title = ride.Name.Length > 0 ? ride.Name : ride.TypeLabel;
        var parts = new List<string>
        {
            ride.StartLocal.ToString("D", CultureInfo.CurrentCulture),
            ride.StartLocal.ToString("t", CultureInfo.CurrentCulture),
            Format.Duration(ride.DurationSeconds),
        };
        double km = ride.DistanceMeters is { } d ? d / 1000 : Track.LengthMeters(track) / 1000;
        parts.Add($"{km:0.0} km");
        if (ride.EffectiveTss is { } tss) parts.Add($"{tss:0} TSS");
        if (ride.EffectiveRpe is { } rpe) parts.Add($"RPE {rpe}");
        Subtitle = string.Join(" · ", parts);
    }

    public static readonly MapStyle[] Styles = { MapStyle.Street, MapStyle.Light, MapStyle.Dark };

    public Workout Ride { get; }
    public IReadOnlyList<IReadOnlyList<GeoPoint>> Tracks { get; }
    public TileCache Tiles { get; }
    public string Title { get; }
    public string Subtitle { get; }

    public IReadOnlyList<string> StyleNames { get; } = new[] { "Street map", "Light", "Dark" };

    public int StyleIndex
    {
        get => _styleIndex;
        set
        {
            this.RaiseAndSetIfChanged(ref _styleIndex, value);
            this.RaisePropertyChanged(nameof(MapStyle));
        }
    }

    public MapStyle MapStyle => Styles[Math.Clamp(_styleIndex, 0, Styles.Length - 1)];

    /// <summary>Show the other rides (faintly) behind this one.</summary>
    public bool ShowOthers
    {
        get => _showOthers;
        set
        {
            this.RaiseAndSetIfChanged(ref _showOthers, value);
            this.RaisePropertyChanged(nameof(FaintTracks));
        }
    }

    /// <summary>The other rides near this one, once loaded (in the background).</summary>
    public IReadOnlyList<IReadOnlyList<GeoPoint>>? FaintTracks => _showOthers ? _otherTracks : null;

    /// <summary>"23 other rides around here", or nothing while they load.</summary>
    public string OthersText { get; private set; } = "";

    /// <summary>Loads the other rides near this one off the UI thread, then shows them.</summary>
    public async Task LoadOthersAsync(Func<IReadOnlyList<IReadOnlyList<GeoPoint>>> load)
    {
        try
        {
            var tracks = await Task.Run(load);
            _otherTracks = tracks;
            OthersText = tracks.Count == 0 ? "No other rides around here" : tracks.Count == 1 ? "1 other ride around here" : $"{tracks.Count} other rides around here";
            this.RaisePropertyChanged(nameof(OthersText));
            this.RaisePropertyChanged(nameof(FaintTracks));
        }
        catch
        {
            // Just this ride, then.
        }
    }
}
