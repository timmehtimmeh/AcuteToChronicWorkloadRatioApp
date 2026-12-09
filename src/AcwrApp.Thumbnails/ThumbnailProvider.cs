using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace AcwrApp.Thumbnails;

/// <summary>
/// The thumbnail handler Explorer creates for each .acwrbackup file: it's given the file as a stream, reads the ride
/// count from the zip comment at the end, and draws the icon with that number on it.
/// </summary>
[GeneratedComClass]
[Guid(ClassId)]
internal sealed partial class ThumbnailProvider : IInitializeWithStream, IThumbnailProvider
{
    public const string ClassId = "8E3B6E0E-4C1A-4B5B-9E7A-3C2F1D6A9B41";

    private const int S_OK = 0, E_UNEXPECTED = unchecked((int)0x8000FFFF), E_FAIL = unchecked((int)0x80004005),
        E_NOTIMPL = unchecked((int)0x80004001), HRESULT_ALREADY_INITIALIZED = unchecked((int)0x800704DF);
    private const int WTSAT_ARGB = 2;

    private bool _initialized;

    /// <summary>The ride count read from the file, or null (an older backup, or not one of ours).</summary>
    internal int? Rides { get; private set; }

    public int Initialize(IStream stream, int grfMode)
    {
        if (_initialized) return HRESULT_ALREADY_INITIALIZED;
        _initialized = true;
        try
        {
            Rides = BackupSummary.ReadRides(Length(stream), (offset, count) => ReadAt(stream, offset, count));
        }
        catch
        {
            Rides = null; // still draw the plain icon
        }
        return S_OK;
    }

    public int GetThumbnail(uint cx, out nint phbmp, out int pdwAlpha)
    {
        phbmp = 0;
        pdwAlpha = WTSAT_ARGB;
        if (!_initialized) return E_UNEXPECTED;
        try
        {
            var pixels = ThumbnailRenderer.Render((int)cx, Rides);
            if (!OperatingSystem.IsWindows()) return E_NOTIMPL; // tests on other systems stop here
            phbmp = Gdi.CreateBitmap((int)Math.Clamp(cx, 8, 2048), pixels);
            return phbmp != 0 ? S_OK : E_FAIL;
        }
        catch
        {
            return E_FAIL;
        }
    }

    private static unsafe long Length(IStream s)
    {
        ulong end;
        Check(s.Seek(0, 2 /* STREAM_SEEK_END */, &end));
        return (long)end;
    }

    private static unsafe byte[] ReadAt(IStream s, long offset, int count)
    {
        ulong pos;
        Check(s.Seek(offset, 0 /* STREAM_SEEK_SET */, &pos));
        var buf = new byte[count];
        int total = 0;
        fixed (byte* p = buf)
        {
            while (total < count)
            {
                uint read;
                int hr = s.Read(p + total, (uint)(count - total), &read);
                if (hr < 0 || read == 0) break;
                total += (int)read;
            }
        }
        return total == count ? buf : buf[..total];
    }

    private static void Check(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }
}
