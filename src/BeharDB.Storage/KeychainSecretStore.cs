using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace BeharDB.Storage;

/// <summary>
/// Keeps each secret as a generic password in the user's login keychain on macOS,
/// under the service BeharDB. Keychain Access shows and removes them like any other password.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class KeychainSecretStore : ISecretStore
{
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const int ItemNotFound = -25300;

    private static readonly byte[] Service = Encoding.UTF8.GetBytes("BeharDB");

    private readonly object _gate = new();

    public string? Get(string key)
    {
        lock (_gate)
        {
            byte[] account = Encoding.UTF8.GetBytes(key);
            int status = SecKeychainFindGenericPassword(
                IntPtr.Zero, (uint)Service.Length, Service, (uint)account.Length, account,
                out uint length, out IntPtr data, IntPtr.Zero);
            if (status == ItemNotFound)
            {
                return null;
            }
            Check(status, "read a password from");
            try
            {
                return Marshal.PtrToStringUTF8(data, (int)length);
            }
            finally
            {
                SecKeychainItemFreeContent(IntPtr.Zero, data);
            }
        }
    }

    public void Set(string key, string value)
    {
        lock (_gate)
        {
            byte[] account = Encoding.UTF8.GetBytes(key);
            byte[] password = Encoding.UTF8.GetBytes(value);
            int status = SecKeychainFindGenericPassword(
                IntPtr.Zero, (uint)Service.Length, Service, (uint)account.Length, account,
                out _, IntPtr.Zero, out IntPtr item);
            if (status == ItemNotFound)
            {
                Check(SecKeychainAddGenericPassword(
                    IntPtr.Zero, (uint)Service.Length, Service, (uint)account.Length, account,
                    (uint)password.Length, password, IntPtr.Zero), "save a password in");
                return;
            }
            Check(status, "read a password from");
            try
            {
                Check(SecKeychainItemModifyAttributesAndData(item, IntPtr.Zero, (uint)password.Length, password),
                    "change a password in");
            }
            finally
            {
                CFRelease(item);
            }
        }
    }

    public void Remove(string key)
    {
        lock (_gate)
        {
            byte[] account = Encoding.UTF8.GetBytes(key);
            int status = SecKeychainFindGenericPassword(
                IntPtr.Zero, (uint)Service.Length, Service, (uint)account.Length, account,
                out _, IntPtr.Zero, out IntPtr item);
            if (status == ItemNotFound)
            {
                return;
            }
            Check(status, "read a password from");
            try
            {
                Check(SecKeychainItemDelete(item), "remove a password from");
            }
            finally
            {
                CFRelease(item);
            }
        }
    }

    private static void Check(int status, string action)
    {
        if (status != 0)
        {
            throw new InvalidOperationException($"BeharDB could not {action} the macOS keychain (error {status}).");
        }
    }

    // Reads the password, without the item.
    [DllImport(Security)]
    private static extern int SecKeychainFindGenericPassword(
        IntPtr keychainOrArray, uint serviceNameLength, byte[] serviceName, uint accountNameLength, byte[] accountName,
        out uint passwordLength, out IntPtr passwordData, IntPtr itemRef);

    // Finds the item, without the password.
    [DllImport(Security)]
    private static extern int SecKeychainFindGenericPassword(
        IntPtr keychainOrArray, uint serviceNameLength, byte[] serviceName, uint accountNameLength, byte[] accountName,
        out uint passwordLength, IntPtr passwordData, out IntPtr itemRef);

    [DllImport(Security)]
    private static extern int SecKeychainAddGenericPassword(
        IntPtr keychain, uint serviceNameLength, byte[] serviceName, uint accountNameLength, byte[] accountName,
        uint passwordLength, byte[] passwordData, IntPtr itemRef);

    [DllImport(Security)]
    private static extern int SecKeychainItemModifyAttributesAndData(IntPtr itemRef, IntPtr attrList, uint length, byte[] data);

    [DllImport(Security)]
    private static extern int SecKeychainItemFreeContent(IntPtr attrList, IntPtr data);

    [DllImport(Security)]
    private static extern int SecKeychainItemDelete(IntPtr itemRef);

    [DllImport(CoreFoundation)]
    private static extern void CFRelease(IntPtr cf);
}
