using System.Reactive;
using AcwrApp.Services;
using ReactiveUI;

namespace AcwrApp.ViewModels;

/// <summary>
/// Settings → Your data → Backup files: whether .acwrbackup files have their icon (and on Windows, the ride count on
/// it) and open with this copy of the app, with a button to set that up, which a copy you build yourself needs.
/// </summary>
public sealed class FileTypeViewModel : ReactiveObject
{
    private string _text = "", _result = "";
    private bool _canRemove;

    public FileTypeViewModel()
    {
        SetUpCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            try
            {
                await Task.Run(FileAssociation.RegisterOrThrow);
                Result = OperatingSystem.IsWindows()
                    ? "Done. Explorer may show the old icons until you open a new Explorer window (thumbnails it saved can take a little longer)."
                    : "Done. Your file manager may need reopening to show the new icon.";
            }
            catch (Exception ex)
            {
                Result = "Couldn't set it up: " + ex.Message;
            }
            Refresh();
        });
        RemoveCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            await Task.Run(FileAssociation.Unregister);
            Result = "Removed. Backup files go back to a plain icon and open with nothing.";
            Refresh();
        });
        Refresh();
    }

    public bool Supported => FileAssociation.Supported;
    public ReactiveCommand<Unit, Unit> SetUpCommand { get; }
    public ReactiveCommand<Unit, Unit> RemoveCommand { get; }

    /// <summary>Where things stand, e.g. "Backup files open with this copy of the app and show their ride count."</summary>
    public string Text { get => _text; private set => this.RaiseAndSetIfChanged(ref _text, value); }
    public string Result { get => _result; private set => this.RaiseAndSetIfChanged(ref _result, value); }
    public bool CanRemove { get => _canRemove; private set => this.RaiseAndSetIfChanged(ref _canRemove, value); }
    public string SetUpText { get; private set; } = "Set up";

    public void Refresh()
    {
        if (!Supported)
        {
            Text = "Backup files get their icon from the app on Windows and Linux.";
            return;
        }
        var (owner, thumbs) = FileAssociation.Status();
        bool win = OperatingSystem.IsWindows();
        string noThumbs = !win ? ""
            : FileAssociation.HasThumbnailHandler ? ""
            : " This copy doesn't have the ride-count thumbnail (AcwrThumbnails.dll isn't next to the app), so they get the plain backup icon. "
              + "Copies from the Releases page have it; to build it yourself, see the README.";
        Text = owner switch
        {
            FileAssociation.Owner.ThisCopy =>
                "Backup files (.acwrbackup) have their own icon" + (thumbs ? " with the number of rides on it" : "")
                + " and open with this copy of the app." + noThumbs,
            FileAssociation.Owner.OtherCopy =>
                "Backup files (.acwrbackup) are set up for another copy of the app (an installed one, or one in another folder). "
                + "Set up makes them open with this one." + noThumbs,
            _ => "Backup files (.acwrbackup) aren't set up yet, so they show a plain icon. The installed app sets this up by itself; "
                 + "a copy you build or unzip yourself needs Set up." + noThumbs,
        };
        CanRemove = owner != FileAssociation.Owner.NoOne;
        SetUpText = owner == FileAssociation.Owner.ThisCopy ? "Set up again" : "Set up";
        this.RaisePropertyChanged(nameof(SetUpText));
    }
}
