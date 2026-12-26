using System.Globalization;
using System.Text;

namespace AcwrApp.Core.Export;

/// <summary>Which planned workouts go into a calendar file.</summary>
/// <param name="UpcomingOnly">Only today's and later plans not yet done; otherwise past plans too.</param>
/// <param name="IncludeRestDays">Planned rest days, as all-day events marked free.</param>
public sealed record CalendarExportOptions(bool UpcomingOnly = true, bool IncludeRestDays = false);

/// <summary>
/// Planned workouts as an iCalendar (.ics) file, which Google Calendar, Apple Calendar and Outlook can import. Each
/// event keeps the workout's ID as its UID, so importing a newer file again updates the events instead of adding
/// copies (in calendar apps that match on UID).
/// </summary>
public static class CalendarExport
{
    public const string ContentType = "text/calendar";

    /// <summary>The planned workouts to export, in date order: not removed, not skipped, and (with
    /// <see cref="CalendarExportOptions.UpcomingOnly"/>) still to do.</summary>
    public static List<Workout> Select(WorkoutStore store, DateOnly today, CalendarExportOptions options) =>
        store.All
            .Where(w => w.IsPlanned && !w.IsDeleted && !w.PlanSkipped)
            .Where(w => options.IncludeRestDays || !w.IsRestDay)
            .Where(w => !options.UpcomingOnly || store.StatusOf(w, today) == PlanStatus.Upcoming)
            .OrderBy(w => w.StartLocal)
            .ToList();

    /// <summary>"Workout plan 2026-12-27 to 2027-01-09.ics", or one workout's own name.</summary>
    public static string FileNameFor(IReadOnlyList<Workout> plans)
    {
        if (plans.Count == 1) return RideExport.FileNameFor(plans[0], "ics");
        if (plans.Count == 0) return "Workout plan.ics";
        var first = plans.Min(w => w.Date);
        var last = plans.Max(w => w.Date);
        return first == last ? $"Workout plan {first:yyyy-MM-dd}.ics" : $"Workout plan {first:yyyy-MM-dd} to {last:yyyy-MM-dd}.ics";
    }

    /// <summary>The .ics text: CRLF line endings, long lines folded, text escaped.</summary>
    public static string ToIcs(IEnumerable<Workout> plans, DateTime nowUtc, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var sb = new StringBuilder();
        void Line(string s) => Fold(sb, s);

        Line("BEGIN:VCALENDAR");
        Line("VERSION:2.0");
        Line("PRODID:-//Workload Ratio//Planned workouts//EN");
        Line("CALSCALE:GREGORIAN");
        Line("METHOD:PUBLISH");
        Line("X-WR-CALNAME:" + Escape("Workout plan"));
        string stamp = nowUtc.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        foreach (var w in plans)
        {
            Line("BEGIN:VEVENT");
            Line($"UID:{w.Id}@workload-ratio");
            Line("DTSTAMP:" + stamp);
            if (w.IsRestDay)
            {
                Line($"DTSTART;VALUE=DATE:{w.Date:yyyyMMdd}");
                Line($"DTEND;VALUE=DATE:{w.Date.AddDays(1):yyyyMMdd}");
                Line("TRANSP:TRANSPARENT"); // a rest day doesn't make you busy
            }
            else
            {
                var start = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(w.StartLocal, DateTimeKind.Unspecified), zone);
                double seconds = w.DurationSeconds > 0 ? w.DurationSeconds : 3600;
                Line("DTSTART:" + start.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture));
                Line("DTEND:" + start.AddSeconds(seconds).ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture));
            }
            Line("SUMMARY:" + Escape(Summary(w)));
            Line("DESCRIPTION:" + Escape(Description(w)));
            Line("CATEGORIES:" + Escape("Training"));
            Line("END:VEVENT");
        }
        Line("END:VCALENDAR");
        return sb.ToString();
    }

    /// <summary>"Endurance (1:30)", "Rest day".</summary>
    public static string Summary(Workout w)
    {
        var name = string.IsNullOrWhiteSpace(w.Name) ? w.TypeLabel : w.Name.Trim();
        return w.IsRestDay || w.DurationSeconds <= 0 ? name : $"{name} ({Duration(w.DurationSeconds)})";
    }

    /// <summary>The targets (duration, RPE, TSS) and the notes.</summary>
    public static string Description(Workout w)
    {
        if (w.IsRestDay) return string.IsNullOrWhiteSpace(w.Notes) ? "Rest day, planned in Workload Ratio." : w.Notes.Trim();
        var targets = new List<string>();
        if (w.DurationSeconds > 0) targets.Add(Duration(w.DurationSeconds));
        if (w.Rpe is { } rpe) targets.Add($"RPE {rpe}");
        if (w.EffectiveTss is { } tss and > 0) targets.Add($"≈{tss:0} TSS");
        var text = targets.Count > 0 ? "Target: " + string.Join(" · ", targets) : "";
        if (!string.IsNullOrWhiteSpace(w.Notes)) text += (text.Length > 0 ? "\n\n" : "") + w.Notes.Trim();
        return text + (text.Length > 0 ? "\n\n" : "") + "Planned in Workload Ratio.";
    }

    private static string Duration(double seconds)
    {
        int m = (int)Math.Round(seconds / 60);
        return $"{m / 60}:{m % 60:00}";
    }

    /// <summary>RFC 5545 text escaping: backslash, semicolon, comma and newlines.</summary>
    internal static string Escape(string s) =>
        s.Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\\n");

    /// <summary>Writes a content line folded at 75 octets (UTF-8), never splitting a character.</summary>
    private static void Fold(StringBuilder sb, string line)
    {
        int octets = 0;
        var e = StringInfo.GetTextElementEnumerator(line);
        while (e.MoveNext())
        {
            var el = (string)e.Current;
            int n = Encoding.UTF8.GetByteCount(el);
            if (octets + n > 75)
            {
                sb.Append("\r\n ");
                octets = 1; // the leading space counts
            }
            sb.Append(el);
            octets += n;
        }
        sb.Append("\r\n");
    }
}
