using AcwrApp.Services;
using AcwrApp.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace AcwrApp.Views;

public partial class SettingsDialog : Window
{
    public SettingsDialog() => InitializeComponent();

    private async void OnOpenKeyPage(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            await Launcher.LaunchUriAsync(new Uri(vm.Garmin.KeyPageUrl));
    }

    private async void OnOpenReleases(object? sender, RoutedEventArgs e) =>
        await Launcher.LaunchUriAsync(new Uri(UpdateService.ReleasesUrl));

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
