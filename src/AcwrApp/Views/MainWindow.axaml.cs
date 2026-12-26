using AcwrApp.Core;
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
        DataContextChanged += (_, _) => ApplyPanelShares();
        // The Map view: the heatmap's preview reports where it's panned to (for "As shown in the preview"), and the
        // ride map where it is (for "As shown on the ride map").
        PreviewMap.ViewChanged += b => Vm?.Heatmap?.OnPreviewMoved(b);
        RideMapControl.ViewChanged += () => { if (Vm is { } vm) vm.LastMapView = RideMapControl.ViewBounds; };
        // Rides map: a click picks the rides passing there; "fit" goes to where you ride most.
        RideMapControl.MapClicked += (at, mpp) => Vm?.RidesMap?.PickAt(at, mpp);
        DataContextChanged += (_, _) =>
        {
            if (Vm is { } vm)
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(MainWindowViewModel.RidesMap) && vm.RidesMap is { } rm)
                        rm.FitAllRequested += () => { if (rm.AllArea is { } a) RideMapControl.FitTo(a); };
                };
        };
    }

    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    // ---- Panel sizes ----
    // The panels share the window in proportion (star sizes), so they all grow and shrink with it; dragging a border
    // changes the proportions, which are saved.

    private const double DefaultSideShare = 1 / 3.5, DefaultChartShare = 1 / 3.0;

    private ColumnDefinition MainColumn => PanelsGrid.ColumnDefinitions[0];
    private ColumnDefinition SideColumn => PanelsGrid.ColumnDefinitions[2];
    private RowDefinition CalendarRow => LeftGrid.RowDefinitions[1];
    private RowDefinition ChartRow => LeftGrid.RowDefinitions[3];

    private void ApplyPanelShares()
    {
        if (Vm is not { } vm) return;
        double side = Math.Clamp(vm.SidePanelShare ?? DefaultSideShare, 0.15, 0.6);
        double chart = Math.Clamp(vm.ChartShare ?? DefaultChartShare, 0.15, 0.7);
        MainColumn.Width = new GridLength(1 - side, GridUnitType.Star);
        SideColumn.Width = new GridLength(side, GridUnitType.Star);
        CalendarRow.Height = new GridLength(1 - chart, GridUnitType.Star);
        ChartRow.Height = new GridLength(chart, GridUnitType.Star);
    }

    private (double Side, double Chart) CurrentShares()
    {
        double w = MainColumn.ActualWidth + SideColumn.ActualWidth, h = CalendarRow.ActualHeight + ChartRow.ActualHeight;
        return (w > 0 ? SideColumn.ActualWidth / w : DefaultSideShare, h > 0 ? ChartRow.ActualHeight / h : DefaultChartShare);
    }

    private void OnSplitterDragged(object? sender, Avalonia.Input.VectorEventArgs e)
    {
        if (Vm is not { } vm) return;
        var (side, chart) = CurrentShares();
        vm.SavePanelShares(side, chart);
        ApplyPanelShares(); // back to proportions, so later window resizes keep them
    }

    private void OnSideSplitterReset(object? sender, Avalonia.Input.TappedEventArgs e)
    {
        if (Vm is not { } vm) return;
        vm.SavePanelShares(null, CurrentShares().Chart);
        ApplyPanelShares();
    }

    private void OnChartSplitterReset(object? sender, Avalonia.Input.TappedEventArgs e)
    {
        if (Vm is not { } vm) return;
        vm.SavePanelShares(CurrentShares().Side, null);
        ApplyPanelShares();
    }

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
    // ---- Placement across an update restart ----

    /// <summary>Where this window is now, for the new version to open it in the same place.</summary>
    public WindowPlacement CapturePlacement()
    {
        bool minimized = WindowState == WindowState.Minimized;
        return new WindowPlacement(IsVisible, minimized ? null : Position.X, minimized ? null : Position.Y,
            Width, Height, WindowState == WindowState.Maximized, DateTime.UtcNow);
    }

    /// <summary>
    /// Puts the window where <paramref name="p"/> says, before it's shown: maximized on the same screen, or a normal
    /// window at the same position and size. A position that's no longer on any screen (a monitor was unplugged) is
    /// ignored, and the window opens as usual.
    /// </summary>
    public void ApplyPlacement(WindowPlacement p)
    {
        bool onScreen = p.X is { } x && p.Y is { } y
            && Screens.All.Any(s => s.WorkingArea.Contains(new Avalonia.PixelPoint(x + 40, y + 40)));
        if (p.Maximized)
        {
            if (onScreen)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = new Avalonia.PixelPoint(p.X!.Value + 40, p.Y!.Value + 40); // maximizes on that screen
            }
            WindowState = WindowState.Maximized;
            return;
        }
        WindowState = WindowState.Normal; // runs FitToScreen first; the saved size and position come after
        Width = Math.Max(MinWidth, p.Width);
        Height = Math.Max(MinHeight, p.Height);
        if (onScreen)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new Avalonia.PixelPoint(p.X!.Value, p.Y!.Value);
        }
    }

    // ---- Rides map ----

    private void OnRideMapZoomIn(object? sender, RoutedEventArgs e) => RideMapControl.ZoomBy(1);
    private void OnRideMapZoomOut(object? sender, RoutedEventArgs e) => RideMapControl.ZoomBy(-1);

    private void OnRideMapFit(object? sender, RoutedEventArgs e)
    {
        if (Vm?.RidesMap is { HasFocus: false, AllArea: { } all }) RideMapControl.FitTo(all);
        else RideMapControl.FitToTracks();
    }

    /// <summary>
    /// Ctrl+Z / Ctrl+Y (Ctrl+Shift+Z too; ⌘ on macOS). A text box that's being edited gets the keys first and
    /// undoes its own typing; everywhere else they undo and redo changes in the app.
    /// </summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape && IsSheetOpen)
        {
            CloseSheet();
            e.Handled = true;
            return;
        }
        if (e.Handled || Vm is not { } vm) return;
        var command = e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Shift);
        bool cmd = command.HasFlag(KeyModifiers.Control) || command.HasFlag(KeyModifiers.Meta);
        if (!cmd) return;
        bool shift = command.HasFlag(KeyModifiers.Shift);
        // Ctrl+1 / 2 / 3: the Calendar | Rides | Heatmap switch.
        if (!shift && e.Key is Key.D1 or Key.NumPad1) { vm.View = MainView.Calendar; e.Handled = true; return; }
        if (!shift && e.Key is Key.D2 or Key.NumPad2) { vm.View = MainView.Rides; e.Handled = true; return; }
        if (!shift && e.Key is Key.D3 or Key.NumPad3) { vm.View = MainView.Heatmap; e.Handled = true; return; }
        if (e.Key == Key.Z && !shift) { vm.Undo(); e.Handled = true; }
        else if (e.Key == Key.Y || (e.Key == Key.Z && shift)) { vm.Redo(); e.Handled = true; }
    }

    private void OnResetChartZoom(object? sender, RoutedEventArgs e) => RatioChart.ResetZoom();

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


    private async void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await ShowSettingsAsync(vm, startTab: 0);
    }

    // ---- Sheets over the app (Settings, Restore), not separate windows ----

    private TaskCompletionSource? _sheetClosed;

    /// <summary>
    /// Shows <paramref name="content"/> as a sheet over the main window (closing any other sheet first); finishes
    /// when it's closed. Esc or a click on the dimmed app closes it. While it's open, the app behind can't be used.
    /// </summary>
    /// <param name="fill">Tall sheets (Settings) take the window's height up to a limit; others fit their content.</param>
    private Task ShowSheet(Control content, double width, bool fill)
    {
        CloseSheet();
        var tcs = _sheetClosed = new TaskCompletionSource();
        SheetPanel.Width = width;
        SheetPanel.VerticalAlignment = fill ? Avalonia.Layout.VerticalAlignment.Stretch : Avalonia.Layout.VerticalAlignment.Center;
        SheetPanel.Child = content;
        MainContent.IsEnabled = false;
        SheetOverlay.IsVisible = true;
        // Slide up and fade in.
        SheetPanel.Opacity = 0;
        SheetPanel.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse("translateY(24px)");
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            SheetPanel.Opacity = 1;
            SheetPanel.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse("none");
            content.Focus();
        }, Avalonia.Threading.DispatcherPriority.Background);
        return tcs.Task;
    }

    /// <summary>Whether a sheet is showing.</summary>
    public bool IsSheetOpen => _sheetClosed != null;

    /// <summary>Closes the sheet that's showing, if any.</summary>
    public void CloseSheet()
    {
        if (_sheetClosed is not { } tcs) return;
        _sheetClosed = null;
        SheetOverlay.IsVisible = false;
        SheetPanel.Child = null;
        MainContent.IsEnabled = true;
        tcs.TrySetResult();
    }

    /// <summary>Shows Settings as a sheet, opened at <paramref name="startTab"/>; finishes when it's closed.</summary>
    public Task ShowSettingsAsync(MainWindowViewModel vm, int startTab)
    {
        if (SheetPanel.Child is SettingsSheet && _sheetClosed is { } open) return open.Task; // already showing
        var sheet = new SettingsSheet { DataContext = new SettingsViewModel(vm.CreateGarminDialogViewModel(), vm, startTab) };
        sheet.CloseRequested += (_, _) => CloseSheet();
        return ShowSheet(sheet, 640, fill: true);
    }

    public bool IsSettingsOpen => SheetPanel.Child is SettingsSheet;
    public void CloseSettings() { if (IsSettingsOpen) CloseSheet(); }

    /// <summary>Asks how to restore a backup: true = replace, false = add, null = cancel (also Esc or a click outside).</summary>
    public async Task<bool?> AskRestoreAsync(Core.Backup.BackupContents backup, string fileName)
    {
        var choice = new TaskCompletionSource<bool?>();
        var sheet = new RestoreSheet(backup, fileName);
        sheet.Chosen += c => { choice.TrySetResult(c); CloseSheet(); };
        var closed = ShowSheet(sheet, 560, fill: false);
        await Task.WhenAny(choice.Task, closed);
        choice.TrySetResult(null);
        return await choice.Task;
    }

    /// <summary>Shows what's in a Strava export and asks whether to import it: true to import.</summary>
    public async Task<bool> AskStravaImportAsync(StravaImportViewModel svm)
    {
        var choice = new TaskCompletionSource<bool>();
        var sheet = new StravaImportSheet(svm);
        sheet.Chosen += c => { choice.TrySetResult(c); CloseSheet(); };
        var closed = ShowSheet(sheet, 560, fill: false);
        await Task.WhenAny(choice.Task, closed);
        choice.TrySetResult(false);
        return await choice.Task;
    }

    // ---- Planned workouts to a calendar app (.ics) ----

    private async void OnExportCalendar(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var options = ((sender as Control)?.Tag as string) switch
        {
            "upcoming-rest" => new Core.Export.CalendarExportOptions(UpcomingOnly: true, IncludeRestDays: true),
            "all" => new Core.Export.CalendarExportOptions(UpcomingOnly: false, IncludeRestDays: false),
            _ => new Core.Export.CalendarExportOptions(),
        };
        var cal = vm.CalendarFor(options);
        if (cal.Count == 0)
        {
            vm.StatusText = options.UpcomingOnly ? "No upcoming planned workouts to export." : "No planned workouts to export.";
            return;
        }
        await SaveCalendarAsync(cal);
    }

    private async void OnExportPlanCalendar(object? sender, RoutedEventArgs e)
    {
        if (CardOf(sender)?.Model is { } plan) await SaveCalendarAsync(MainWindowViewModel.CalendarFor(plan));
    }

    private async Task SaveCalendarAsync(CalendarFile cal)
    {
        if (Vm is not { } vm) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = cal.Count == 1 ? "Save the plan as a calendar file" : $"Save {cal.Count} planned workouts as a calendar file",
            SuggestedFileName = cal.FileName,
            DefaultExtension = "ics",
            FileTypeChoices = new[] { new FilePickerFileType("Calendar file") { Patterns = new[] { "*.ics" }, MimeTypes = new[] { "text/calendar" } } },
            ShowOverwritePrompt = true,
        });
        if (file is null) return;
        try
        {
            await using var s = await file.OpenWriteAsync();
            s.SetLength(0);
            await s.WriteAsync(new System.Text.UTF8Encoding(false).GetBytes(cal.Text));
            vm.StatusText = MainWindowViewModel.CalendarSavedText(cal.Count, file.Name);
        }
        catch (Exception ex)
        {
            vm.StatusText = $"Couldn't save {file.Name}: {ex.Message}";
        }
    }

    // ---- Export… on a workout card ----

    private static WorkoutViewModel? CardOf(object? sender) => (sender as Control)?.DataContext as WorkoutViewModel;

    /// <summary>Asks where to save, suggesting a file name from the workout's date and name. Null if cancelled.</summary>
    private async Task<IStorageFile?> AskSaveAsync(Core.Workout w, string extension, string typeName)
    {
        return await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export " + (w.Name.Length > 0 ? w.Name : "workout"),
            SuggestedFileName = Core.Export.RideExport.FileNameFor(w, extension),
            DefaultExtension = extension,
            FileTypeChoices = new[] { new FilePickerFileType(typeName) { Patterns = new[] { "*." + extension } } },
            ShowOverwritePrompt = true,
        });
    }

    private async Task SaveAsync(IStorageFile file, byte[] bytes, string what)
    {
        if (Vm is not { } vm) return;
        try
        {
            await using var s = await file.OpenWriteAsync();
            s.SetLength(0);
            await s.WriteAsync(bytes);
            vm.StatusText = $"Saved {what}: {file.Name}";
        }
        catch (Exception ex)
        {
            vm.StatusText = $"Couldn't save {file.Name}: {ex.Message}";
        }
    }

    private async void OnExportFit(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || CardOf(sender)?.Model is not { } w) return;
        // Ask first, so the download isn't wasted if you cancel.
        if (await AskSaveAsync(w, "fit", "FIT file") is not { } file) return;
        if (await vm.DownloadOriginalFitAsync(w) is { } bytes) await SaveAsync(file, bytes, "the original FIT file");
    }

    private async void OnExportGpx(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || CardOf(sender)?.Model is not { } w) return;
        if (vm.GpxFor(w) is not { } gpx) { vm.StatusText = "This ride's GPS track isn't here yet."; return; }
        if (await AskSaveAsync(w, "gpx", "GPX file") is { } file) await SaveAsync(file, System.Text.Encoding.UTF8.GetBytes(gpx), "the GPS track");
    }

    private async void OnExportCsv(object? sender, RoutedEventArgs e)
    {
        if (Vm is null || CardOf(sender)?.Model is not { } w) return;
        if (await AskSaveAsync(w, "csv", "CSV file") is { } file)
            await SaveAsync(file, System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(MainWindowViewModel.CsvFor(w))).ToArray(), "the summary");
    }

    private async void OnImportStravaZipClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await StravaImportSheet.PickAndRunAsync(this, vm, folder: false);
    }

    private async void OnImportStravaFolderClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await StravaImportSheet.PickAndRunAsync(this, vm, folder: true);
    }

    private void OnSheetScrimPressed(object? sender, PointerPressedEventArgs e)
    {
        CloseSheet();
        e.Handled = true;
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
                new FilePickerFileType("Workout files") { Patterns = new[] { "*.fit", "*.FIT", "*.gpx", "*.tcx", "*.gz", "*.zip", "*.csv", "*" + Core.Backup.DataBackup.Extension } },
                new FilePickerFileType("FIT files") { Patterns = new[] { "*.fit", "*.FIT" } },
                new FilePickerFileType("Garmin CSV export") { Patterns = new[] { "*.csv" } },
                new FilePickerFileType("All files") { Patterns = new[] { "*" } },
            },
        });
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        await ImportOrRestoreAsync(vm, paths);
    }

    /// <summary>
    /// Backups (from Export all my data) go to restore, Strava exports (a zip or a folder) to the Strava import, and
    /// everything else is imported as workouts.
    /// </summary>
    private async Task ImportOrRestoreAsync(MainWindowViewModel vm, List<string> paths)
    {
        var backups = paths.Where(Core.Backup.DataBackup.IsBackup).ToList();
        var strava = paths.Except(backups).Where(Core.Import.StravaArchive.IsArchive).ToList();
        var folders = paths.Where(Directory.Exists).Except(strava).ToList();
        await vm.ImportFilesAsync(paths.Except(backups).Except(strava).Except(folders).ToList());
        foreach (var b in backups) await RestoreSheet.RunAsync(this, vm, b);
        foreach (var x in strava) await StravaImportSheet.RunAsync(this, vm, x);
        if (folders.Count > 0 && strava.Count == 0)
            vm.StatusText = $"{Path.GetFileName(Path.TrimEndingDirectorySeparator(folders[0]))} isn't a Strava export (no activities.csv or activities folder). Drop the files themselves to import them.";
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
        await ImportOrRestoreAsync(vm, paths);
    }
}
