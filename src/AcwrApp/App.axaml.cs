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

    /// <summary>Where the window was before restarting to install an update; used when the window next opens.</summary>
    private WindowPlacement? _placement;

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

            // Restarted to install an update: open the window again if it was open, where it was. (Velopack may start
            // the new version with or without --background, depending on how the restart came about.)
            _placement = WindowPlacement.Take(AppPaths.RestartWindowFile, DateTime.UtcNow);
            bool reopen = _placement?.Open == true;
            if (!Program.StartInBackground || Program.OpenFile != null || reopen) ShowWindow(bringToFront: reopen);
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
            _vm.Update.RememberWindow = RememberWindowForRestart;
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

    private void ShowWindow() => ShowWindow(bringToFront: false);

    private void ShowWindow(bool bringToFront)
    {
        if (_vm == null) return;
        if (_window == null)
        {
            _window = new MainWindow { DataContext = _vm };
            _window.Closing += OnWindowClosing;
            _window.Closed += (_, _) => _window = null;
            if (_placement is { } p) _window.ApplyPlacement(p);
            _placement = null;
        }
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        if (bringToFront)
        {
            // Started by the updater, not by a click: Windows may leave the new window behind others (or only flash
            // it in the taskbar). Briefly keeping it on top brings it forward.
            var w = _window;
            w.Topmost = true;
            DispatcherTimer.RunOnce(() => { w.Topmost = false; w.Activate(); }, TimeSpan.FromMilliseconds(300));
        }
    }

    /// <summary>Just before restarting to install an update: note whether the window is open and where.</summary>
    private void RememberWindowForRestart()
    {
        if (_window == null) return; // never opened (started in the tray): it opens as usual later
        var p = _window.CapturePlacement();
        p.Save(AppPaths.RestartWindowFile);
        // This app is in the foreground now; let the new version take the foreground when it starts.
        if (p.Open && OperatingSystem.IsWindows()) NativeMethods.AllowSetForegroundWindow(NativeMethods.AsfwAny);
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

internal static partial class NativeMethods
{
    public const int AsfwAny = -1;

    /// <summary>Lets another process (here, the new version started by the updater) bring its window to the front.</summary>
    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    public static partial bool AllowSetForegroundWindow(int processId);
}
