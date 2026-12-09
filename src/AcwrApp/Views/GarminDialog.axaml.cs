using AcwrApp.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace AcwrApp.Views;

public partial class GarminDialog : Window
{
    public GarminDialog() => InitializeComponent();

    private async void OnOpenKeyPage(object? sender, RoutedEventArgs e)
    {
        if (DataContext is GarminDialogViewModel vm)
            await Launcher.LaunchUriAsync(new Uri(vm.KeyPageUrl));
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
