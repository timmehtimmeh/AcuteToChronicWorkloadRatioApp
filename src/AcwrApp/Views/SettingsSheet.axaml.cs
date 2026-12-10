using AcwrApp.Services;
using AcwrApp.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace AcwrApp.Views;

/// <summary>Settings, shown as a sheet over the main window. <see cref="CloseRequested"/> when Done is pressed.</summary>
public partial class SettingsSheet : UserControl
{
    public SettingsSheet()
    {
        InitializeComponent();
        DataFolderText.Text = AppPaths.DataDir;
    }

    /// <summary>Done was pressed.</summary>
    public event EventHandler? CloseRequested;

    private Window? Owner => TopLevel.GetTopLevel(this) as Window;

    private async void OnExportData(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm && Owner is { } owner) await RestoreSheet.ExportAsync(owner, vm.Main);
    }

    private async void OnRestoreData(object? sender, RoutedEventArgs e)
    {
        // The restore sheet takes Settings' place.
        if (DataContext is SettingsViewModel vm && Owner is MainWindow owner) await RestoreSheet.PickAndRestoreAsync(owner, vm.Main);
    }

    private async void OnOpenDataFolder(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.DataDir);
        if (Owner is { } owner) await owner.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(AppPaths.DataDir));
    }

    private async void OnOpenKeyPage(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm && Owner is { } owner)
            await owner.Launcher.LaunchUriAsync(new Uri(vm.Garmin.KeyPageUrl));
    }

    private async void OnOpenReleases(object? sender, RoutedEventArgs e)
    {
        if (Owner is { } owner) await owner.Launcher.LaunchUriAsync(new Uri(UpdateService.ReleasesUrl));
    }

    private void OnClose(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
