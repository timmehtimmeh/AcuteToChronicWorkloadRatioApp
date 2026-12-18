using AcwrApp.Core;
using AcwrApp.Core.Garmin;
using AcwrApp.Services;
using AcwrApp.Services.Notifications;
using AcwrApp.ViewModels;
using AcwrApp.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;

namespace AcwrApp;

public partial class App : Application
{
    private MainWindowViewModel? _vm;
    private MainWindow? _window;
    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private INotifier? _notifier;
    private bool _quitting;
    private TrayIcon? _tray;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        Palette.IsDark = ActualThemeVariant == ThemeVariant.Dark;
        ActualThemeVariantChanged += (_, _) => ApplyTheme();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _desktop = desktop;
            _notifier = Notifier.Create();
            _vm = CreateMainViewModel(_notifier, OpenUrl);
            _vm.ShowWindowRequested += ShowWindow;

            SetUpTray();
            SingleInstance.WatchForShowRequests(file => Dispatcher.UIThread.Post(() =>
            {
                ShowWindow();
                if (file != null) OpenBackup(file);
            }));
            desktop.Exit += (_, _) => { _vm.SaveNow(); _notifier.Dispose(); };

            if (!Program.StartInBackground || Program.OpenFile != null) ShowWindow();
            if (Program.OpenFile is { } opened) Dispatcher.UIThread.Post(() => OpenBackup(opened), DispatcherPriority.Background);

            // Installed copies own the .acwrbackup file type: icon, double-click to restore, ride-count thumbnails.
            // A copy you build yourself does once you've pressed Set up in Settings → Your data; after that it keeps
            // the registration up to date too (e.g. a newly built thumbnail handler).
            bool installed = _vm.Update.IsInstalled;
            Task.Run(() =>
            {
                if (installed || FileAssociation.Status().Owner == FileAssociation.Owner.ThisCopy) FileAssociation.Register();
            });

            // The window is "in the background" when it's hidden in the tray (or the app started there).
            _vm.Update.IsInBackground = () => _window is null || !_window.IsVisible;
            // Look for an update shortly after starting, then twice a day (the app may live in the tray for days).
            DispatcherTimer.RunOnce(() => _ = _vm.Update.CheckAsync(userAsked: false), TimeSpan.FromSeconds(10));
            // Roll "today" over at midnight (the app can sit in the tray for days).
            var dayTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            dayTimer.Tick += (_, _) =>
            {
                _vm.CheckDayRollover();
                _vm.CheckAutoSync();
            };
            dayTimer.Start();
            // Catch up on an automatic sync that came due while the computer was off.
            DispatcherTimer.RunOnce(() => _vm.CheckAutoSync(), TimeSpan.FromSeconds(20));
            // Watch the auto-import folders, and look through them for anything that arrived while the app was closed.
            _vm.AutoImport.Start(TimeSpan.FromSeconds(8));

            var updateTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(12) };
            updateTimer.Tick += (_, _) => _ = _vm.Update.CheckAsync(userAsked: false);
            updateTimer.Start();
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Keeps colours that are set from code in step with the system's light/dark setting.</summary>
    public void ApplyTheme()
    {
        bool dark = ActualThemeVariant == ThemeVariant.Dark;
        if (dark == Palette.IsDark) return;
        Palette.IsDark = dark;
        _vm?.OnThemeChanged();
    }

    /// <summary>A backup was double-clicked: ask how to restore it.</summary>
    private void OpenBackup(string path)
    {
        if (_window is { } w && _vm is { } vm) _ = Views.RestoreSheet.RunAsync(w, vm, path);
    }

    private void ShowWindow()
    {
        if (_vm == null) return;
        if (_window == null)
        {
            _window = new MainWindow { DataContext = _vm };
            _window.Closing += OnWindowClosing;
            _window.Closed += (_, _) => _window = null;
        }
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_quitting || _vm == null) return;
        _vm.SaveNow();
        if (_vm.KeepRunningInTray && TrayIcon.GetIcons(this) is { Count: > 0 })
        {
            // Hide instead of closing so reminders keep working; the tray icon brings it back.
            e.Cancel = true;
            _window?.Hide();
            _vm.Update.OnWentToBackground(); // a downloaded update installs now (restarting into the tray)
        }
        else
        {
            Quit();
        }
    }

    private void Quit()
    {
        _quitting = true;
        _vm?.SaveNow();
        _vm?.Update.OnQuitting(); // a downloaded update installs as the app exits
        _desktop?.Shutdown();
    }

    private void SetUpTray()
    {
        try
        {
            var open = new NativeMenuItem("Open Workload Ratio");
            open.Click += (_, _) => ShowWindow();
            var sync = new NativeMenuItem("Sync Garmin");
            sync.Click += (_, _) => _ = _vm?.SyncGarminAsync();
            var quit = new NativeMenuItem("Quit");
            quit.Click += (_, _) => Quit();

            var tray = new TrayIcon
            {
                Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://AcwrApp/Assets/app.ico"))),
                ToolTipText = _vm?.TrayToolTip ?? "Workload Ratio",
                Menu = new NativeMenu { Items = { open, sync, new NativeMenuItemSeparator(), quit } },
            };
            tray.Clicked += (_, _) => ShowWindow();
            TrayIcon.SetIcons(this, new TrayIcons { tray });
            _tray = tray;

            // Hover text shows today's ratios and follows every change.
            if (_vm != null)
                _vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(MainWindowViewModel.TrayToolTip) && _tray != null)
                        _tray.ToolTipText = _vm.TrayToolTip;
                };
        }
        catch
        {
            // No tray on this desktop: closing the window quits instead.
        }
    }

    private static void OpenUrl(string url)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { /* nothing to do */ }
    }

    public static MainWindowViewModel CreateMainViewModel(INotifier? notifier = null, Action<string>? openUrl = null)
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

        var vm = new MainWindowViewModel(store, settings, garmin, saveEnabled: loadError == null,
            notifier: notifier, updates: new UpdateService(), openUrl: openUrl);
        if (loadError != null)
            vm.StatusText = loadError + " Changes won't be saved until this is fixed, so nothing gets overwritten.";
        return vm;
    }
}
