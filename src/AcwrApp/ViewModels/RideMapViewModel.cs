using System.Globalization;
using AcwrApp.Core;
using AcwrApp.Services.Maps;
using ReactiveUI;

namespace AcwrApp.ViewModels;

/// <summary>The ride map window: one ride's GPS track on a map.</summary>
public sealed class RideMapViewModel : ReactiveObject
{
    private int _styleIndex;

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
}
