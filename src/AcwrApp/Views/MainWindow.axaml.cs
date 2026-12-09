using AcwrApp.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace AcwrApp.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        Closing += (_, _) => Vm?.SaveNow();
        DataContextChanged += (_, _) =>
        {
            if (Vm is { } vm) vm.RideMapRequested += ShowRideMap;
        };
    }

    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    /// <summary>
    /// The window starts maximized. When it's restored to a normal window, make sure that fits on the screen too
    /// (the default size is too big for smaller or high-scaling displays).
    /// </summary>
    protected override void OnPropertyChanged(Avalonia.AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty && WindowState == WindowState.Normal) FitToScreen();
    }

    private void FitToScreen()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen == null) return;
        var area = screen.WorkingArea.Size.ToSize(screen.Scaling);
        double w = Math.Max(MinWidth, Math.Min(Width, area.Width * 0.92));
        double h = Math.Max(MinHeight, Math.Min(Height, area.Height * 0.92));
        if (w < Width || h < Height)
        {
            Width = w;
            Height = h;
            var wa = screen.WorkingArea;
            Position = new Avalonia.PixelPoint(
                wa.X + (int)((wa.Width - w * screen.Scaling) / 2), wa.Y + (int)((wa.Height - h * screen.Scaling) / 2));
        }
    }
    private RideMapWindow? _rideMap;

    /// <summary>One map window, reused: clicking another ride's "Show map" swaps the ride in it.</summary>
    private void ShowRideMap(RideMapViewModel map)
    {
        if (_rideMap == null)
        {
            _rideMap = new RideMapWindow();
            _rideMap.Closed += (_, _) => _rideMap = null;
            _rideMap.ViewChanged += b => { if (Vm is { } vm) vm.LastMapView = b; };
            _rideMap.DataContext = map;
            _rideMap.Show(this);
        }
        else
        {
            _rideMap.DataContext = map;
            _rideMap.Activate();
        }
    }

    /// <summary>
    /// Ctrl+Z / Ctrl+Y (Ctrl+Shift+Z too; ⌘ on macOS). A text box that's being edited gets the keys first and
    /// undoes its own typing; everywhere else they undo and redo changes in the app.
    /// </summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || Vm is not { } vm) return;
        var command = e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Shift);
        bool cmd = command.HasFlag(KeyModifiers.Control) || command.HasFlag(KeyModifiers.Meta);
        if (!cmd) return;
        bool shift = command.HasFlag(KeyModifiers.Shift);
        if (e.Key == Key.Z && !shift) { vm.Undo(); e.Handled = true; }
        else if (e.Key == Key.Y || (e.Key == Key.Z && shift)) { vm.Redo(); e.Handled = true; }
    }

    private async void OnSyncClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (!vm.HasGarminKey)
        {
            await ShowSettingsAsync(vm, startTab: 0);
            if (!vm.HasGarminKey) return;
        }
        await vm.SyncGarminAsync();
    }

    private void OnHeatmapClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        new HeatmapWindow { DataContext = new HeatmapViewModel(vm) }.Show(this);
    }

    private async void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await ShowSettingsAsync(vm, startTab: 0);
    }

    private async Task ShowSettingsAsync(MainWindowViewModel vm, int startTab)
    {
        var dialog = new SettingsDialog { DataContext = new SettingsViewModel(vm.CreateGarminDialogViewModel(), vm, startTab) };
        await dialog.ShowDialog(this);
    }

    private async void OnImportClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import workouts",
            AllowMultiple = true,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Workout files") { Patterns = new[] { "*.fit", "*.FIT", "*.zip", "*.csv" } },
                new FilePickerFileType("FIT files") { Patterns = new[] { "*.fit", "*.FIT" } },
                new FilePickerFileType("Garmin CSV export") { Patterns = new[] { "*.csv" } },
                new FilePickerFileType("All files") { Patterns = new[] { "*" } },
            },
        });
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        await vm.ImportFilesAsync(paths);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
#pragma warning disable CS0618 // GetFiles is the 11.x API
        e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None;
#pragma warning restore CS0618
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (Vm is not { } vm) return;
#pragma warning disable CS0618
        var files = e.Data.GetFiles();
#pragma warning restore CS0618
        if (files == null) return;
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        await vm.ImportFilesAsync(paths);
    }
}
