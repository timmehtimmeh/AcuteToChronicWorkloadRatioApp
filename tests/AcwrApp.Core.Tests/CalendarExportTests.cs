using System.Text;
using AcwrApp.Core;
using AcwrApp.Core.Export;

namespace AcwrApp.Core.Tests;

public sealed class CalendarExportTests
{
    private static readonly TimeZoneInfo LosAngeles = TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");
    private static readonly DateOnly Today = new(2026, 12, 26);

    private static Workout Plan(int inDays, string name, int minutes, int? rpe = 4, double? tss = 60, string notes = "", int hour = 8) => new()
    {
        Source = WorkoutSource.Planned,
        StartLocal = Today.AddDays(inDays).ToDateTime(new TimeOnly(hour, 0)),
        Name = name, TypeKey = name == "Rest day" ? "rest" : "road_biking",
        DurationSeconds = minutes * 60, Rpe = rpe, TssOverride = tss, Notes = notes,
    };

    private static WorkoutStore Store(params Workout[] ws)
    {
        var store = new WorkoutStore(Path.Combine(Path.GetTempPath(), "acwr-ics-" + Guid.NewGuid().ToString("N") + ".json"));
        foreach (var w in ws) store.Add(w);
        return store;
    }

    [Fact]
    public void WritesAnEventPerPlanInUtc()
    {
        var p = Plan(1, "Endurance", 90, notes: "Easy spin, keep it conversational");
        var ics = CalendarExport.ToIcs(new[] { p }, new DateTime(2026, 12, 26, 18, 0, 0, DateTimeKind.Utc), LosAngeles);
        Assert.StartsWith("BEGIN:VCALENDAR\r\nVERSION:2.0\r\n", ics);
        Assert.EndsWith("END:VCALENDAR\r\n", ics);
        Assert.DoesNotContain("\n", ics.Replace("\r\n", ""));     // CRLF only
        Assert.Contains($"UID:{p.Id}@workload-ratio\r\n", ics);
        Assert.Contains("DTSTART:20261227T160000Z\r\n", ics);    // 8:00 in Los Angeles, winter
        Assert.Contains("DTEND:20261227T173000Z\r\n", ics);
        Assert.Contains("SUMMARY:Endurance (1:30)\r\n", ics);
        Assert.Contains("DTSTAMP:20261226T180000Z\r\n", ics);
        var desc = Unfold(ics).Split("\r\n").Single(l => l.StartsWith("DESCRIPTION:"));
        Assert.Equal("DESCRIPTION:Target: 1:30 · RPE 4 · ≈60 TSS\\n\\nEasy spin\\, keep it conversational\\n\\nPlanned in Workload Ratio.", desc);
    }

    [Fact]
    public void DaylightSavingIsHandled() =>
        Assert.Contains("DTSTART:20270601T150000Z", CalendarExport.ToIcs(new[] { Plan(157, "Tempo", 60) }, DateTime.UtcNow, LosAngeles));

    [Fact]
    public void RestDaysAreAllDayAndFree()
    {
        var ics = CalendarExport.ToIcs(new[] { Plan(2, "Rest day", 0, null, 0) }, DateTime.UtcNow, LosAngeles);
        Assert.Contains("DTSTART;VALUE=DATE:20261228\r\n", ics);
        Assert.Contains("DTEND;VALUE=DATE:20261229\r\n", ics);
        Assert.Contains("TRANSP:TRANSPARENT\r\n", ics);
        Assert.Contains("SUMMARY:Rest day\r\n", ics);
    }

    [Fact]
    public void LongLinesFoldWithoutSplittingCharacters()
    {
        var notes = string.Concat(Enumerable.Repeat("Sweet spot 2×20 at 90 % — keep cadence 95; café stop after 🚴. ", 6));
        var ics = CalendarExport.ToIcs(new[] { Plan(1, "Sweet spot", 75, notes: notes) }, DateTime.UtcNow, LosAngeles);
        foreach (var line in ics.Split("\r\n")) Assert.True(Encoding.UTF8.GetByteCount(line) <= 75, line);
        Assert.Contains(CalendarExport.Escape(notes.Trim()), Unfold(ics));
        Assert.DoesNotContain("\uFFFD", Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(ics)));
    }

    [Fact]
    public void PicksUpcomingPlansByDefault()
    {
        var past = Plan(-3, "Old plan", 60);
        var skipped = Plan(2, "Skipped", 60); skipped.PlanSkipped = true;
        var removed = Plan(3, "Removed", 60); removed.IsDeleted = true;
        var rest = Plan(4, "Rest day", 0, null, 0);
        var done = Plan(0, "Done today", 60);
        var ride = new Workout { Source = WorkoutSource.Garmin, StartLocal = Today.ToDateTime(new TimeOnly(7, 0)), DurationSeconds = 3600, Tss = 50 };
        var later2 = Plan(5, "Later 2", 60);
        var later1 = Plan(1, "Later 1", 60);
        var store = Store(past, skipped, removed, rest, done, ride, later2, later1);

        Assert.Equal(new[] { "Later 1", "Later 2" }, CalendarExport.Select(store, Today, new()).Select(w => w.Name));
        Assert.Equal(new[] { "Later 1", "Rest day", "Later 2" },
            CalendarExport.Select(store, Today, new(IncludeRestDays: true)).Select(w => w.Name));
        Assert.Equal(new[] { "Old plan", "Done today", "Later 1", "Later 2" },
            CalendarExport.Select(store, Today, new(UpcomingOnly: false)).Select(w => w.Name));
    }

    [Fact]
    public void FileNames()
    {
        Assert.Equal("Workout plan 2026-12-27 to 2027-01-02.ics", CalendarExport.FileNameFor(new[] { Plan(1, "A", 60), Plan(7, "B", 60) }));
        Assert.Equal("2026-12-27 Endurance.ics", CalendarExport.FileNameFor(new[] { Plan(1, "Endurance", 60) }));
    }

    private static string Unfold(string ics) => ics.Replace("\r\n ", "");
}
