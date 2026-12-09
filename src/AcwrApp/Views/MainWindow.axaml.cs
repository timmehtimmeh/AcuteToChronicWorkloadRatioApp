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
    }

    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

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
