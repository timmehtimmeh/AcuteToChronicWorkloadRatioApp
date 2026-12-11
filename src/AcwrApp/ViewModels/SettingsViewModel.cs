namespace AcwrApp.ViewModels;

/// <summary>The Settings window: Garmin key, reminders and background, updates.</summary>
public sealed class SettingsViewModel
{
    public SettingsViewModel(GarminDialogViewModel garmin, MainWindowViewModel main, int startTab = 0)
    {
        Garmin = garmin;
        Main = main;
        StartTab = startTab;
    }

    public GarminDialogViewModel Garmin { get; }
    public MainWindowViewModel Main { get; }
    public int StartTab { get; }

    /// <summary>Your data → Backup files: their icon and what opens them.</summary>
    public FileTypeViewModel FileType { get; } = new();

    // The collapsible sections of Your data. Collapsing one is remembered.
    public bool AutoImportExpanded { get => Expanded("auto-import"); set => SetExpanded("auto-import", value); }
    public bool BackupExpanded { get => Expanded("backup"); set => SetExpanded("backup", value); }
    public bool BackupFilesExpanded { get => Expanded("backup-files"); set => SetExpanded("backup-files", value); }
    public bool DataFolderExpanded { get => Expanded("data-folder"); set => SetExpanded("data-folder", value); }

    private bool Expanded(string key) => !Main.Settings.CollapsedSettingsSections.Contains(key);

    private void SetExpanded(string key, bool expanded)
    {
        var list = Main.Settings.CollapsedSettingsSections;
        if (expanded == !list.Contains(key)) return;
        if (expanded) list.Remove(key); else list.Add(key);
        Main.SaveSettings();
    }
}
