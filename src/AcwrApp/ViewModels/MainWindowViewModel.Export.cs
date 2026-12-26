using AcwrApp.Core;
using AcwrApp.Core.Export;
using AcwrApp.Core.Garmin;

namespace AcwrApp.ViewModels;

// Exporting one workout from its card: the original FIT file (from Garmin), its GPS track (GPX) or a CSV summary.
public partial class MainWindowViewModel
{
    /// <summary>
    /// Downloads the ride's original FIT file from Garmin again (the app doesn't keep it). Null, with the reason in the
    /// status bar, if there's no Garmin key or Garmin doesn't have a file for it.
    /// </summary>
    public async Task<byte[]?> DownloadOriginalFitAsync(Workout w)
    {
        if (w.GarminActivityId is not { } id) { StatusText = "This workout didn't come from Garmin, so there's no original file to fetch."; return null; }
        if (!_garmin.HasKey) { StatusText = "Add your Garmin key in Settings → Garmin to download the original file."; return null; }
        IsBusy = true;
        StatusText = $"Downloading {w.Name} from Garmin…";
        try
        {
            var bytes = await _garmin.DownloadFitAsync(id, CancellationToken.None);
            StatusText = "";
            return bytes;
        }
        catch (GarminException ex)
        {
            StatusText = ex.NoFile || ex.Status is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Gone
                ? "Garmin has no file for this activity (an activity added by hand on Garmin Connect, say)."
                : "Couldn't download it from Garmin: " + ex.Message;
            return null;
        }
        catch (Exception ex)
        {
            StatusText = "Couldn't download it from Garmin: " + ex.Message;
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>The ride's GPS track as GPX, or null if the app doesn't have its track.</summary>
    public string? GpxFor(Workout w) =>
        Tracks.Load(w.Id) is { Count: > 1 } track ? RideExport.ToGpx(w, track) : null;

    public static string CsvFor(Workout w) => RideExport.ToCsv(new[] { w });

    // ---- Planned workouts for a calendar app ----

    /// <summary>The planned workouts these options pick, as an .ics file, with a suggested file name.</summary>
    public CalendarFile CalendarFor(CalendarExportOptions options)
    {
        var plans = CalendarExport.Select(_store, _today(), options);
        return new CalendarFile(CalendarExport.ToIcs(plans, DateTime.UtcNow), plans.Count, CalendarExport.FileNameFor(plans));
    }

    /// <summary>One planned workout as an .ics file.</summary>
    public static CalendarFile CalendarFor(Workout plan) =>
        new(CalendarExport.ToIcs(new[] { plan }, DateTime.UtcNow), 1, CalendarExport.FileNameFor(new[] { plan }));

    /// <summary>What to say once the file is saved: how many, and how to get them into a calendar app.</summary>
    public static string CalendarSavedText(int count, string fileName) =>
        $"Saved {(count == 1 ? "1 planned workout" : $"{count} planned workouts")} to {fileName}. " +
        "To add them, import the file in Google Calendar (Settings → Import & export), or open the file with Apple Calendar or Outlook. " +
        "Exporting again later updates the same events in Apple Calendar and Outlook.";
}

/// <summary>An .ics file ready to save.</summary>
public sealed record CalendarFile(string Text, int Count, string FileName);
