using AcwrApp.Core;
using AcwrApp.Core.Garmin;
using AcwrApp.Services;
using AcwrApp.ViewModels;
using AcwrApp.Views;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace AcwrApp;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow { DataContext = CreateMainViewModel() };
        }
        base.OnFrameworkInitializationCompleted();
    }

    public static MainWindowViewModel CreateMainViewModel()
    {
        var store = new WorkoutStore(AppPaths.WorkoutsFile);
        string? loadError = null;
        try
        {
            store.Load();
        }
        catch (Exception ex)
        {
            loadError = $"Couldn't read {AppPaths.WorkoutsFile}: {ex.Message}";
        }

        var settings = AppSettings.Load(AppPaths.SettingsFile);
        var garmin = new GarminConnectService(new HttpClient { Timeout = TimeSpan.FromSeconds(60) });
        garmin.SetKey(GarminKeyStore.Load());

        var vm = new MainWindowViewModel(store, settings, garmin, saveEnabled: loadError == null);
        if (loadError != null)
            vm.StatusText = loadError + " Changes won't be saved until this is fixed, so nothing gets overwritten.";
        return vm;
    }
}
