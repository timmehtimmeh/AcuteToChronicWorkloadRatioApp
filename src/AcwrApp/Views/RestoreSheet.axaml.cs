using System.Globalization;
using AcwrApp.Core.Backup;
using AcwrApp.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace AcwrApp.Views;

/// <summary>
/// Asks whether a backup should replace what's here or be added to it, as a sheet over the main window.
/// <see cref="Chosen"/>: true (replace), false (add) or null (cancel).
/// </summary>
public partial class RestoreSheet : UserControl
{
    public RestoreSheet() => InitializeComponent();

    public RestoreSheet(BackupContents b, string fileName) : this()
    {
        Heading.Text = fileName;
        var made = b.CreatedUtc.ToLocalTime().ToString("f", CultureInfo.CurrentCulture);
        Contents.Text = $"Made {made}{(b.Computer.Length > 0 ? $" on {b.Computer}" : "")}: {b.WorkoutCount:#,0} workouts, " +
                        $"{b.PlannedCount:#,0} planned rides and {b.Tracks.Count:#,0} GPS tracks" +
                        (b.Settings != null ? ", plus settings." : ".");
    }

    /// <summary>A button was pressed: true = replace, false = add, null = cancel.</summary>
    public event Action<bool?>? Chosen;

    private void OnReplace(object? sender, RoutedEventArgs e) => Chosen?.Invoke(true);
    private void OnMerge(object? sender, RoutedEventArgs e) => Chosen?.Invoke(false);
    private void OnCancel(object? sender, RoutedEventArgs e) => Chosen?.Invoke(null);

    /// <summary>Reads <paramref name="path"/>, asks how to restore it (as a sheet), and does it.</summary>
    public static async Task RunAsync(MainWindow owner, MainWindowViewModel vm, string path)
    {
        if (await vm.ReadBackupAsync(path) is not { } backup) return;
        var choice = await owner.AskRestoreAsync(backup, Path.GetFileName(path));
        if (choice is { } replace) vm.RestoreBackup(backup, replace);
    }

    /// <summary>Asks where to save, then exports.</summary>
    public static async Task ExportAsync(Window owner, MainWindowViewModel vm)
    {
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export all your data",
            SuggestedFileName = vm.SuggestedBackupName,
            DefaultExtension = DataBackup.Extension.TrimStart('.'),
            FileTypeChoices = new[] { new FilePickerFileType("Workload ratio backup") { Patterns = new[] { "*" + DataBackup.Extension } } },
        });
        if (file?.TryGetLocalPath() is { } path) await vm.ExportBackupAsync(path);
    }

    /// <summary>Asks for a backup file, then restores it.</summary>
    public static async Task PickAndRestoreAsync(MainWindow owner, MainWindowViewModel vm)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Restore from a backup",
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Workload ratio backup") { Patterns = new[] { "*" + DataBackup.Extension } },
                new FilePickerFileType("All files") { Patterns = new[] { "*" } },
            },
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) await RunAsync(owner, vm, path);
    }
}
