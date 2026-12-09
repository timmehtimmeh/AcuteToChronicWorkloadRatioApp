using AcwrApp.Services;
using AcwrApp.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace AcwrApp.Views;

public partial class SettingsDialog : Window
{
    public SettingsDialog()
    {
        InitializeComponent();
        DataFolderText.Text = AppPaths.DataDir;
    }

    private async void OnExportData(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm) await RestoreDialog.ExportAsync(this, vm.Main);
    }

    private async void OnRestoreData(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm) await RestoreDialog.PickAndRestoreAsync(this, vm.Main);
    }

    private async void OnOpenDataFolder(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.DataDir);
        await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(AppPaths.DataDir));
    }

    private async void OnOpenKeyPage(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            await Launcher.LaunchUriAsync(new Uri(vm.Garmin.KeyPageUrl));
    }

    private async void OnOpenReleases(object? sender, RoutedEventArgs e) =>
        await Launcher.LaunchUriAsync(new Uri(UpdateService.ReleasesUrl));

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
