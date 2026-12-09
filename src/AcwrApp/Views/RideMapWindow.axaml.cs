using AcwrApp.Core;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace AcwrApp.Views;

public partial class RideMapWindow : Window
{
    public RideMapWindow()
    {
        InitializeComponent();
        Map.ViewChanged += () => ViewChanged?.Invoke(Map.ViewBounds);
    }

    /// <summary>The area on screen changed (for the heatmap's "same area as the ride map").</summary>
    public event Action<GeoBounds>? ViewChanged;

    private void OnZoomIn(object? sender, RoutedEventArgs e) => Map.ZoomBy(1);
    private void OnZoomOut(object? sender, RoutedEventArgs e) => Map.ZoomBy(-1);
    private void OnFit(object? sender, RoutedEventArgs e) => Map.FitToTracks();
}
