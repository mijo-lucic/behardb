using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace BeharDB.Storage;

/// <summary>
/// Keeps each secret in the desktop's keyring on Linux (GNOME Keyring, KWallet or another Secret Service),
/// through libsecret. Seahorse ("Passwords and Keys") shows them under the label BeharDB.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class LibSecretSecretStore : ISecretStore
{
    private const string LibSecret = "libsecret-1.so.0";
    private const string GLib = "libglib-2.0.so.0";
    private const string KeyAttribute = "key";

    private static readonly Lazy<IntPtr> Schema = new(CreateSchema);
    private static readonly Lazy<(IntPtr Hash, IntPtr Equal)> StringFunctions = new(() =>
    {
        IntPtr glib = NativeLibrary.Load(GLib);
        return (NativeLibrary.GetExport(glib, "g_str_hash"), NativeLibrary.GetExport(glib, "g_str_equal"));
    });

    private readonly object _gate = new();

    /// <summary>
    /// True when libsecret is installed and a Secret Service answers. A desktop session has one;
    /// a server, a container or WSL often does not.
    /// </summary>
    public static bool IsAvailable()
    {
        try
        {
            new LibSecretSecretStore().Get("availability-check");
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            return false;
        }
    }

    public string? Get(string key)
    {
        lock (_gate)
        {
            return WithAttributes(key, attributes =>
            {
                IntPtr password = secret_password_lookupv_sync(Schema.Value, attributes, IntPtr.Zero, out IntPtr error);
                ThrowOn(error, "read a password from");
                if (password == IntPtr.Zero)
                {
                    return null;
                }
                try
                {
                    return Marshal.PtrToStringUTF8(password);
                }
                finally
                {
                    secret_password_free(password);
                }
            });
        }
    }

    public void Set(string key, string value)
    {
        lock (_gate)
        {
            WithAttributes(key, attributes =>
            {
                secret_password_storev_sync(Schema.Value, attributes, null, $"BeharDB: {key}", value, IntPtr.Zero, out IntPtr error);
                ThrowOn(error, "save a password in");
                return (string?)null;
            });
        }
    }

    public void Remove(string key)
    {
        lock (_gate)
        {
            WithAttributes(key, attributes =>
            {
                secret_password_clearv_sync(Schema.Value, attributes, IntPtr.Zero, out IntPtr error);
                ThrowOn(error, "remove a password from");
                return (string?)null;
            });
        }
    }

    private static string? WithAttributes(string key, Func<IntPtr, string?> call)
    {
        var (hash, equal) = StringFunctions.Value;
        IntPtr table = g_hash_table_new(hash, equal);
        IntPtr name = Marshal.StringToCoTaskMemUTF8(KeyAttribute);
        IntPtr value = Marshal.StringToCoTaskMemUTF8(key);
        try
        {
            g_hash_table_insert(table, name, value);
            return call(table);
        }
        finally
        {
            g_hash_table_unref(table);
            Marshal.FreeCoTaskMem(name);
            Marshal.FreeCoTaskMem(value);
        }
    }

    private static void ThrowOn(IntPtr error, string action)
    {
        if (error == IntPtr.Zero)
        {
            return;
        }
        // GError: a 32-bit domain, a 32-bit code, then the message.
        string message = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(error, 8)) ?? "unknown error";
        g_error_free(error);
        throw new InvalidOperationException($"BeharDB could not {action} the keyring: {message}");
    }

    /// <summary>
    /// A SecretSchema with one string attribute, laid out as libsecret declares it:
    /// name, flags, 32 attributes of a name and a type, then reserved fields. It lives as long as the process.
    /// </summary>
    private static IntPtr CreateSchema()
    {
        int pointer = IntPtr.Size;
        int attribute = pointer * 2;
        int size = pointer * 2 + attribute * 32 + pointer + pointer * 7;
        IntPtr schema = Marshal.AllocHGlobal(size);
        for (int i = 0; i < size; i++)
        {
            Marshal.WriteByte(schema, i, 0);
        }
        Marshal.WriteIntPtr(schema, 0, Marshal.StringToCoTaskMemUTF8("app.behardb.Secret"));
        Marshal.WriteInt32(schema, pointer, 0); // SECRET_SCHEMA_NONE
        Marshal.WriteIntPtr(schema, pointer * 2, Marshal.StringToCoTaskMemUTF8(KeyAttribute));
        Marshal.WriteInt32(schema, pointer * 3, 0); // SECRET_SCHEMA_ATTRIBUTE_STRING
        return schema;
    }

    [DllImport(LibSecret)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool secret_password_storev_sync(
        IntPtr schema, IntPtr attributes, [MarshalAs(UnmanagedType.LPUTF8Str)] string? collection,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string label, [MarshalAs(UnmanagedType.LPUTF8Str)] string password,
        IntPtr cancellable, out IntPtr error);

    [DllImport(LibSecret)]
    private static extern IntPtr secret_password_lookupv_sync(IntPtr schema, IntPtr attributes, IntPtr cancellable, out IntPtr error);

    [DllImport(LibSecret)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool secret_password_clearv_sync(IntPtr schema, IntPtr attributes, IntPtr cancellable, out IntPtr error);

    [DllImport(LibSecret)]
    private static extern void secret_password_free(IntPtr password);

    [DllImport(GLib)]
    private static extern IntPtr g_hash_table_new(IntPtr hashFunc, IntPtr keyEqualFunc);

    [DllImport(GLib)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool g_hash_table_insert(IntPtr table, IntPtr key, IntPtr value);

    [DllImport(GLib)]
    private static extern void g_hash_table_unref(IntPtr table);

    [DllImport(GLib)]
    private static extern void g_error_free(IntPtr error);
}
