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
}
