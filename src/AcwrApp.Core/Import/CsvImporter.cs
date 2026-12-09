using System.Globalization;
using System.Text;

namespace AcwrApp.Core.Import;

/// <summary>
/// Reads the CSV that Garmin Connect's Activities page exports (the <b>Export CSV</b> link), and any simple CSV
/// of your own with a date column plus some of: duration, RPE, TSS, title, type.
/// Columns are found by name, so their order doesn't matter.
/// </summary>
public static class CsvImporter
{
    public sealed record CsvResult(IReadOnlyList<Workout> Workouts, int SkippedRows);

    public static CsvResult ReadFile(string path) => Read(File.ReadAllText(path));

    public static CsvResult Read(string text)
    {
        var rows = ParseRows(text);
        if (rows.Count < 2) return new CsvResult(Array.Empty<Workout>(), 0);

        var header = rows[0].Select(Normalize).ToList();
        int Col(params string[] names)
        {
            foreach (var n in names)
            {
                int i = header.IndexOf(n);
                if (i >= 0) return i;
            }
            foreach (var n in names)
            {
                int i = header.FindIndex(h => h.StartsWith(n, StringComparison.Ordinal));
                if (i >= 0) return i;
            }
            return -1;
        }

        int date = Col("date", "start time", "start", "starttimelocal");
        int time = Col("time", "duration", "moving time", "elapsed time");
        int minutes = Col("minutes", "duration (min)", "duration min");
        int title = Col("title", "name", "activity name");
        int type = Col("activity type", "type", "sport");
        int tss = Col("training stress score", "tss");
        int np = Col("normalized power");
        int avgPower = Col("avg power", "average power");
        int avgHr = Col("avg hr", "average hr", "average heart rate");
        int rpe = Col("rpe", "perceived effort", "effort");
        int notes = Col("notes", "comment");

        if (date < 0) throw new InvalidDataException("The CSV has no Date column.");

        var list = new List<Workout>();
        int skipped = 0;
        foreach (var row in rows.Skip(1))
        {
            string Cell(int i) => i >= 0 && i < row.Count ? row[i].Trim() : "";
            if (row.All(string.IsNullOrWhiteSpace)) continue;

            if (!TryParseDate(Cell(date), out var start))
            {
                skipped++;
                continue;
            }

            double duration = ParseDuration(Cell(time)) ?? (ParseNumber(Cell(minutes)) * 60) ?? 0;
            var typeText = Cell(type);
            var w = new Workout
            {
                Source = WorkoutSource.Csv,
                StartLocal = start,
                Name = Cell(title),
                TypeKey = typeText.Length > 0 ? typeText.ToLowerInvariant().Replace(' ', '_') : "",
                DurationSeconds = duration,
                Tss = Positive(ParseNumber(Cell(tss))),
                NormalizedPower = Positive(ParseNumber(Cell(np))),
                AveragePower = Positive(ParseNumber(Cell(avgPower))),
                AverageHr = Positive(ParseNumber(Cell(avgHr))),
                Notes = Cell(notes),
            };
            if (ParseNumber(Cell(rpe)) is { } r && r >= 1 && r <= 10) w.Rpe = (int)Math.Round(r);
            list.Add(w);
        }
        return new CsvResult(list, skipped);
    }

    /// <summary>Lower-case, trimmed, and without ® / ™ marks ("Training Stress Score®" → "training stress score").</summary>
    private static string Normalize(string h) =>
        new string(h.Where(c => c != '®' && c != '™' && c != '﻿').ToArray()).Trim().ToLowerInvariant();

    private static readonly string[] DateFormats =
    {
        "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd",
        "M/d/yyyy H:mm:ss", "M/d/yyyy H:mm", "M/d/yyyy h:mm:ss tt", "M/d/yyyy h:mm tt", "M/d/yyyy",
    };

    public static bool TryParseDate(string s, out DateTime value) =>
        DateTime.TryParseExact(s, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out value)
        || DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out value);

    /// <summary>"1:02:03", "45:12", "01:02:03.4" → seconds. Plain numbers are taken as minutes.</summary>
    public static double? ParseDuration(string s)
    {
        if (string.IsNullOrWhiteSpace(s) || s == "--") return null;
        var parts = s.Split(':');
        if (parts.Length == 1) return ParseNumber(s) * 60;
        double total = 0;
        foreach (var p in parts)
        {
            if (!double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return null;
            total = total * 60 + v;
        }
        return total;
    }

    /// <summary>"1,234.5" → 1234.5; "--" or blank → null.</summary>
    public static double? ParseNumber(string s)
    {
        if (string.IsNullOrWhiteSpace(s) || s == "--") return null;
        return double.TryParse(s.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    private static double? Positive(double? v) => v is > 0 ? v : null;

    /// <summary>A small RFC 4180 reader: quoted fields, doubled quotes, and line breaks inside quotes.</summary>
    public static List<List<string>> ParseRows(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else inQuotes = false;
                }
                else field.Append(c);
                continue;
            }

            switch (c)
            {
                case '"': inQuotes = true; break;
                case ',': row.Add(field.ToString()); field.Clear(); break;
                case '\r': break;
                case '\n':
                    row.Add(field.ToString()); field.Clear();
                    rows.Add(row); row = new List<string>();
                    break;
                default: field.Append(c); break;
            }
        }
        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }
        return rows;
    }
}
