using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace AcwrApp.Thumbnails;

/// <summary>The DLL's COM entry points: Explorer asks for a class factory, which makes thumbnail providers.</summary>
public static unsafe class Exports
{
    private const int S_OK = 0, S_FALSE = 1, CLASS_E_CLASSNOTAVAILABLE = unchecked((int)0x80040111),
        CLASS_E_NOAGGREGATION = unchecked((int)0x80040110), E_POINTER = unchecked((int)0x80004003), E_FAIL = unchecked((int)0x80004005);

    internal static readonly StrategyBasedComWrappers Wrappers = new();
    internal static readonly Guid Clsid = new(ThumbnailProvider.ClassId);

    [UnmanagedCallersOnly(EntryPoint = "DllGetClassObject")]
    public static int DllGetClassObject(Guid* clsid, Guid* riid, nint* ppv)
    {
        if (ppv == null) return E_POINTER;
        *ppv = 0;
        if (*clsid != Clsid) return CLASS_E_CLASSNOTAVAILABLE;
        try
        {
            return QueryInterface(new ClassFactory(), *riid, ppv);
        }
        catch (Exception ex)
        {
            return ex.HResult < 0 ? ex.HResult : E_FAIL;
        }
    }

    /// <summary>Explorer may keep the DLL loaded; that's fine.</summary>
    [UnmanagedCallersOnly(EntryPoint = "DllCanUnloadNow")]
    public static int DllCanUnloadNow() => S_FALSE;

    internal static int QueryInterface(object obj, Guid iid, nint* ppv)
    {
        nint unknown = Wrappers.GetOrCreateComInterfaceForObject(obj, CreateComInterfaceFlags.None);
        try
        {
            return Marshal.QueryInterface(unknown, ref iid, out *ppv);
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }
}

[GeneratedComClass]
internal sealed partial class ClassFactory : IClassFactory
{
    public unsafe int CreateInstance(nint outer, in Guid riid, out nint ppv)
    {
        ppv = 0;
        if (outer != 0) return unchecked((int)0x80040110); // CLASS_E_NOAGGREGATION
        nint result;
        int hr = Exports.QueryInterface(new ThumbnailProvider(), riid, &result);
        ppv = result;
        return hr;
    }

    public int LockServer(bool fLock) => 0;
}
