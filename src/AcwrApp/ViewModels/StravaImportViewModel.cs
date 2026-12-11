using System.Globalization;
using AcwrApp.Core;
using AcwrApp.Core.Import;
using ReactiveUI;

namespace AcwrApp.ViewModels;

/// <summary>
/// What's in a Strava export and what importing it would do, for the sheet that asks before importing. Built from
/// activities.csv alone (quick); the activity files are only read when you import.
/// </summary>
public sealed class StravaImportViewModel : ReactiveObject
{
    private readonly IReadOnlyList<(Workout Csv, bool Matched)> _rows;
    private readonly int _fileCount;
    private bool _ridesOnly, _skipVirtual;

    /// <param name="rows">Each activity as its CSV row describes it, and whether it matches a workout already here.</param>
    /// <param name="fileCount">For an export without a readable activities.csv: how many activity files it has.</param>
    public StravaImportViewModel(string path, bool isZip, IReadOnlyList<(Workout Csv, bool Matched)> rows, int fileCount,
        bool ridesOnly, bool skipVirtual)
    {
        Path = path;
        _rows = rows;
        _fileCount = fileCount;
        _ridesOnly = ridesOnly;
        _skipVirtual = skipVirtual;
        Heading = (isZip ? "" : "Folder: ") + System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(path));

        if (rows.Count == 0)
        {
            Contents = fileCount == 0
                ? "This export has no activities in it."
                : $"{fileCount:#,0} activity files. Its activities.csv isn't one this app can read (it may be in another " +
                  "language), so each file is read on its own: names and the effort you entered on Strava won't come across.";
            return;
        }
        int ridesCount = rows.Count(r => r.Csv.IsRide), virtualCount = rows.Count(r => r.Csv.IsRide && r.Csv.IsVirtual);
        int withEffort = rows.Count(r => r.Csv.StravaRpe is not null);
        var first = rows.Min(r => r.Csv.StartLocal);
        var last = rows.Max(r => r.Csv.StartLocal);
        Contents = $"{rows.Count:#,0} activities from {first.ToString("MMM yyyy", CultureInfo.CurrentCulture)} to " +
                   $"{last.ToString("MMM yyyy", CultureInfo.CurrentCulture)}: {ridesCount:#,0} rides" +
                   (virtualCount > 0 ? $" ({virtualCount:#,0} of them virtual)" : "") +
                   $" and {rows.Count - ridesCount:#,0} other {(rows.Count - ridesCount == 1 ? "activity" : "activities")}." +
                   (withEffort > 0 ? $" {withEffort:#,0} have a perceived exertion from Strava, used as their RPE unless you've entered one." : "");
    }

    public string Path { get; }
    public string Heading { get; }
    public string Contents { get; }

    /// <summary>The export has an activities.csv we can read (so the options and counts can be shown).</summary>
    public bool HasRows => _rows.Count > 0;

    public bool RidesOnly
    {
        get => _ridesOnly;
        set { this.RaiseAndSetIfChanged(ref _ridesOnly, value); Notify(); }
    }

    public bool SkipVirtual
    {
        get => _skipVirtual;
        set { this.RaiseAndSetIfChanged(ref _skipVirtual, value); Notify(); }
    }

    public StravaImportOptions Options => new(_ridesOnly, _skipVirtual);

    private void Notify()
    {
        this.RaisePropertyChanged(nameof(Plan));
        this.RaisePropertyChanged(nameof(CanImport));
        this.RaisePropertyChanged(nameof(ImportButtonText));
    }

    private (int Taken, int New, int Matched) Counts()
    {
        var o = Options;
        int taken = 0, matched = 0;
        foreach (var (w, m) in _rows)
        {
            if (!o.Includes(w)) continue;
            taken++;
            if (m) matched++;
        }
        return (taken, taken - matched, matched);
    }

    /// <summary>What the import will do, for the options as they are.</summary>
    public string Plan
    {
        get
        {
            if (!HasRows) return _fileCount > 0 ? $"All {_fileCount:#,0} files will be read; any already here are matched up." : "";
            var (taken, added, matched) = Counts();
            if (taken == 0) return "Nothing to import with these options.";
            var s = $"{added:#,0} new {(added == 1 ? "activity" : "activities")} will be added.";
            if (matched > 0)
                s += $" {matched:#,0} {(matched == 1 ? "is" : "are")} already here (from Garmin or an earlier import): " +
                     "they only get what they're missing (a GPS track, power, the effort from Strava), nothing else changes.";
            return s;
        }
    }

    public bool CanImport => !HasRows ? _fileCount > 0 : Counts().Taken > 0;

    public string ImportButtonText => !HasRows ? "Import" : $"Import {Counts().Taken:#,0}";
}
