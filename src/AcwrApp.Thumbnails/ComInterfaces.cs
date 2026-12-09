using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace AcwrApp.Thumbnails;

// The COM interfaces Explorer uses for thumbnails, declared for .NET's COM source generator (works with Native AOT).
// Method order matters: it's the vtable order from the Windows SDK headers.

[GeneratedComInterface]
[Guid("00000001-0000-0000-C000-000000000046")]
internal partial interface IClassFactory
{
    [PreserveSig] int CreateInstance(nint outer, in Guid riid, out nint ppv);
    [PreserveSig] int LockServer([MarshalAs(UnmanagedType.Bool)] bool fLock);
}

[GeneratedComInterface]
[Guid("0c733a30-2a1c-11ce-ade5-00aa0044773d")]
internal unsafe partial interface ISequentialStream
{
    [PreserveSig] int Read(byte* pv, uint cb, uint* pcbRead);
    [PreserveSig] int Write(byte* pv, uint cb, uint* pcbWritten);
}

[GeneratedComInterface]
[Guid("0000000c-0000-0000-C000-000000000046")]
internal unsafe partial interface IStream : ISequentialStream
{
    [PreserveSig] int Seek(long dlibMove, int dwOrigin, ulong* plibNewPosition);
    [PreserveSig] int SetSize(ulong libNewSize);
    [PreserveSig] int CopyTo(nint pstm, ulong cb, ulong* pcbRead, ulong* pcbWritten);
    [PreserveSig] int Commit(int grfCommitFlags);
    [PreserveSig] int Revert();
    [PreserveSig] int LockRegion(ulong libOffset, ulong cb, int dwLockType);
    [PreserveSig] int UnlockRegion(ulong libOffset, ulong cb, int dwLockType);
    [PreserveSig] int Stat(nint pstatstg, int grfStatFlag);
    [PreserveSig] int Clone(out nint ppstm);
}

[GeneratedComInterface]
[Guid("b824b49d-22ac-4161-ac8a-9916e8fa3f7f")]
internal partial interface IInitializeWithStream
{
    [PreserveSig] int Initialize(IStream pstream, int grfMode);
}

[GeneratedComInterface]
[Guid("e357fccd-a995-4576-b01f-234630154e96")]
internal partial interface IThumbnailProvider
{
    [PreserveSig] int GetThumbnail(uint cx, out nint phbmp, out int pdwAlpha);
}
