using AcwrApp.Services;
using Avalonia;
using ReactiveUI.Avalonia;
using Velopack;

namespace AcwrApp;

internal static class Program
{
    /// <summary>True when started at sign-in with --background: start in the tray, no window.</summary>
    public static bool StartInBackground { get; private set; }

    /// <summary>A backup file the app was asked to open (double-clicked in the file manager), or null.</summary>
    public static string? OpenFile { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        // Must run first: Velopack uses it to install, update and uninstall the app.
        var velopack = VelopackApp.Build();
        if (OperatingSystem.IsWindows())
        {
            // Clean up what the app added outside its own folder.
            velopack = velopack.OnBeforeUninstallFastCallback(_ =>
            {
                AutoStart.Set(false);
                FileAssociation.Unregister();
#if WINDOWS_TOAST
                Services.Notifications.WindowsToastNotifier.Uninstall();
#endif
            });
        }
        velopack.Run();

        OpenFile = args.FirstOrDefault(a => a.EndsWith(FileAssociation.Extension, StringComparison.OrdinalIgnoreCase) && File.Exists(a)) is { } f
            ? Path.GetFullPath(f) : null;

        // A second copy just asks the running one to show its window (and open the file), then quits.
        if (!SingleInstance.TryClaim())
        {
            SingleInstance.SignalShow(OpenFile);
            return;
        }

        StartInBackground = args.Contains(AutoStart.BackgroundArg);
#if WINDOWS_TOAST
        // Started by pressing a notification button while the app was closed: handle it without opening the window.
        if (Microsoft.Toolkit.Uwp.Notifications.ToastNotificationManagerCompat.WasCurrentProcessToastActivated())
            StartInBackground = true;
#endif
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace()
            // Default ReactiveUI set-up for Avalonia (UI-thread scheduler, activation, bindings); nothing extra.
            .UseReactiveUI(_ => { });
}
