using AcwrApp.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace AcwrApp.Views;

/// <summary>
/// Shows what's in a Strava export and asks before importing it, as a sheet over the main window.
/// <see cref="Chosen"/>: true (import) or false (cancel).
/// </summary>
public partial class StravaImportSheet : UserControl
{
    public StravaImportSheet() => InitializeComponent();

    public StravaImportSheet(StravaImportViewModel vm) : this() => DataContext = vm;

    public event Action<bool>? Chosen;

    private void OnImport(object? sender, RoutedEventArgs e) => Chosen?.Invoke(true);
    private void OnCancel(object? sender, RoutedEventArgs e) => Chosen?.Invoke(false);

    /// <summary>Reads the export at <paramref name="path"/> (a zip or a folder), asks, and imports it.</summary>
    public static async Task RunAsync(MainWindow owner, MainWindowViewModel vm, string path)
    {
        if (await vm.ScanStravaExportAsync(path) is not { } svm) return;
        if (await owner.AskStravaImportAsync(svm)) await vm.ImportStravaExportAsync(svm.Path, svm.Options);
    }

    /// <summary>Asks for the export (the zip Strava sends, or the folder it unzips to), then imports it.</summary>
    public static async Task PickAndRunAsync(MainWindow owner, MainWindowViewModel vm, bool folder)
    {
        string? path;
        if (folder)
        {
            var dirs = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Choose your unzipped Strava export",
            });
            path = dirs.FirstOrDefault()?.TryGetLocalPath();
        }
        else
        {
            var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose your Strava export",
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("Strava export") { Patterns = new[] { "*.zip" } },
                    new FilePickerFileType("All files") { Patterns = new[] { "*" } },
                },
            });
            path = files.FirstOrDefault()?.TryGetLocalPath();
        }
        if (path is null) return;
        if (!Core.Import.StravaArchive.IsArchive(path))
        {
            vm.StatusText = $"{Path.GetFileName(Path.TrimEndingDirectorySeparator(path))} isn't a Strava export: it has no activities.csv or activities folder.";
            return;
        }
        await RunAsync(owner, vm, path);
    }
}
