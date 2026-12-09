using AcwrApp.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace AcwrApp.Views;

public partial class HeatmapWindow : Window
{
    public HeatmapWindow()
    {
        InitializeComponent();
        Closed += (_, _) => Vm?.Detach();
        PreviewMap.ViewChanged += b => Vm?.OnPreviewMoved(b);
    }

    private HeatmapViewModel? Vm => DataContext as HeatmapViewModel;

    private async void OnExport(object? sender, RoutedEventArgs e) => await Export(all: false);
    private async void OnExportAll(object? sender, RoutedEventArgs e) => await Export(all: true);

    private async Task Export(bool all)
    {
        if (Vm is not { } vm) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = all ? "Export a heatmap of all rides" : "Export heatmap",
            SuggestedFileName = vm.SuggestedFileName(all),
            DefaultExtension = "png",
            FileTypeChoices = new[] { new FilePickerFileType("PNG image") { Patterns = new[] { "*.png" } } },
        });
        if (file?.TryGetLocalPath() is { } path) await vm.ExportAsync(path, all);
    }
}
