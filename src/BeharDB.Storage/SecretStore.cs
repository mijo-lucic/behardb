using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BeharDB.Storage;

public interface ISecretStore
{
    string? Get(string key);

    void Set(string key, string value);

    void Remove(string key);
}

public static class SecretStores
{
    /// <summary>
    /// Where this system keeps passwords: DPAPI on Windows, the keychain on macOS,
    /// and on Linux the desktop's keyring, or a file only the user can read when there is none.
    /// </summary>
    public static ISecretStore ForThisSystem(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            return new DpapiSecretStore(directory);
        }
        if (OperatingSystem.IsMacOS())
        {
            return new KeychainSecretStore();
        }
        if (OperatingSystem.IsLinux() && LibSecretSecretStore.IsAvailable())
        {
            return new LibSecretSecretStore();
        }
        return new UserOnlyFileSecretStore(directory);
    }
}

/// <summary>
/// Keeps secrets in secrets.json, each encrypted with Windows DPAPI for the current user.
/// The file is useless on another machine or under another Windows account.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiSecretStore : ISecretStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("BeharDB.secrets.v1");

    private readonly string _path;
    private readonly object _gate = new();

    public DpapiSecretStore(string directory) => _path = Path.Combine(directory, "secrets.json");

    public string? Get(string key)
    {
        lock (_gate)
        {
            if (!Read().TryGetValue(key, out string? encoded))
            {
                return null;
            }

            byte[] plain = ProtectedData.Unprotect(
                Convert.FromBase64String(encoded), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
    }

    public void Set(string key, string value)
    {
        lock (_gate)
        {
            var all = Read();
            byte[] cipher = ProtectedData.Protect(
                Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser);
            all[key] = Convert.ToBase64String(cipher);
            Write(all);
        }
    }

    public void Remove(string key)
    {
        lock (_gate)
        {
            var all = Read();
            if (all.Remove(key))
            {
                Write(all);
            }
        }
    }

    private Dictionary<string, string> Read() =>
        File.Exists(_path)
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_path)) ?? []
            : [];

    private void Write(Dictionary<string, string> all) =>
        AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(all));
}
