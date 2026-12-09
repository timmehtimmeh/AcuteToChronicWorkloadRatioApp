using System.Text;

namespace AcwrApp.Thumbnails;

/// <summary>
/// Reads the ride count a backup carries in its zip comment ("acwr-backup;rides=412;workouts=455"). The comment is
/// at the very end of the file, so only the last few kilobytes are read and nothing is unpacked.
/// </summary>
internal static class BackupSummary
{
    private const uint EndOfCentralDirectory = 0x06054b50;
    private const int EocdSize = 22;

    /// <param name="length">The file's length.</param>
    /// <param name="readAt">Reads up to <c>count</c> bytes from <c>offset</c>.</param>
    public static int? ReadRides(long length, Func<long, int, byte[]> readAt)
    {
        if (length < EocdSize) return null;
        int tail = (int)Math.Min(length, EocdSize + ushort.MaxValue);
        var buf = readAt(length - tail, tail);
        // The end-of-central-directory record is the last thing in the file, followed only by the comment.
        for (int i = buf.Length - EocdSize; i >= 0; i--)
        {
            if (BitConverter.ToUInt32(buf, i) != EndOfCentralDirectory) continue;
            int commentLength = BitConverter.ToUInt16(buf, i + 20);
            if (i + EocdSize + commentLength > buf.Length) continue;
            return ParseRides(Encoding.UTF8.GetString(buf, i + EocdSize, commentLength));
        }
        return null;
    }

    public static int? ParseRides(string comment)
    {
        if (!comment.StartsWith("acwr-backup", StringComparison.Ordinal)) return null;
        foreach (var part in comment.Split(';'))
            if (part.StartsWith("rides=", StringComparison.Ordinal) && int.TryParse(part.AsSpan(6), out int n) && n >= 0)
                return n;
        return null;
    }
}
