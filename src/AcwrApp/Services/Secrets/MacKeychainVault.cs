using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace AcwrApp.Services.Secrets;

/// <summary>
/// macOS: a generic password in your login Keychain (it shows in Keychain Access under the service name). The
/// Keychain encrypts it and unlocks with your Mac login, so the app reads the key at start without asking. Because
/// the app isn't signed by an Apple developer ID, macOS may ask once after an update whether it may use the item:
/// choose Always Allow.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed partial class MacKeychainVault : ISecretVault
{
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const int ErrSecSuccess = 0, ErrSecItemNotFound = -25300;

    private readonly byte[] _service;
    private readonly byte[] _account;

    public MacKeychainVault(string service, string account)
    {
        _service = Encoding.UTF8.GetBytes(service);
        _account = Encoding.UTF8.GetBytes(account);
    }

    public string Name => "the macOS Keychain";

    public Task<string?> GetAsync() => Task.Run(() =>
    {
        int status = SecKeychainFindGenericPassword(0, (uint)_service.Length, _service, (uint)_account.Length, _account,
            out uint length, out nint data, out nint item);
        if (status != ErrSecSuccess) return null;
        try
        {
            var bytes = new byte[length];
            Marshal.Copy(data, bytes, 0, (int)length);
            return (string?)Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            SecKeychainItemFreeContent(0, data);
            if (item != 0) CFRelease(item);
        }
    });

    public Task<bool> SetAsync(string secret) => Task.Run(() =>
    {
        var bytes = Encoding.UTF8.GetBytes(secret);
        int status = SecKeychainFindGenericPassword(0, (uint)_service.Length, _service, (uint)_account.Length, _account,
            out _, out nint data, out nint item);
        if (status == ErrSecSuccess)
        {
            try
            {
                if (data != 0) SecKeychainItemFreeContent(0, data);
                return SecKeychainItemModifyAttributesAndData(item, 0, (uint)bytes.Length, bytes) == ErrSecSuccess;
            }
            finally
            {
                if (item != 0) CFRelease(item);
            }
        }
        if (status != ErrSecItemNotFound) return false;
        return SecKeychainAddGenericPassword(0, (uint)_service.Length, _service, (uint)_account.Length, _account,
            (uint)bytes.Length, bytes, 0) == ErrSecSuccess;
    });

    public Task DeleteAsync() => Task.Run(() =>
    {
        if (SecKeychainFindGenericPassword(0, (uint)_service.Length, _service, (uint)_account.Length, _account,
                out _, out nint data, out nint item) != ErrSecSuccess) return;
        if (data != 0) SecKeychainItemFreeContent(0, data);
        SecKeychainItemDelete(item);
        if (item != 0) CFRelease(item);
    });

    // The classic Keychain C API: simple, and still supported on current macOS for the login keychain.

    [LibraryImport(Security)]
    private static partial int SecKeychainFindGenericPassword(nint keychainOrArray, uint serviceNameLength, byte[] serviceName,
        uint accountNameLength, byte[] accountName, out uint passwordLength, out nint passwordData, out nint itemRef);

    [LibraryImport(Security)]
    private static partial int SecKeychainAddGenericPassword(nint keychain, uint serviceNameLength, byte[] serviceName,
        uint accountNameLength, byte[] accountName, uint passwordLength, byte[] passwordData, nint itemRef);

    [LibraryImport(Security)]
    private static partial int SecKeychainItemModifyAttributesAndData(nint itemRef, nint attrList, uint length, byte[] data);

    [LibraryImport(Security)]
    private static partial int SecKeychainItemDelete(nint itemRef);

    [LibraryImport(Security)]
    private static partial int SecKeychainItemFreeContent(nint attrList, nint data);

    [LibraryImport(CoreFoundation)]
    private static partial void CFRelease(nint cf);
}
