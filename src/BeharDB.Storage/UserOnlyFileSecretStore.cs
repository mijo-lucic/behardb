using System.Runtime.Versioning;
using System.Text.Json;

namespace BeharDB.Storage;

/// <summary>
/// Keeps secrets in secrets.json that only the current user may read or write (mode 600),
/// as PostgreSQL itself does with .pgpass. BeharDB uses it on Linux when no keyring answers.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class UserOnlyFileSecretStore : ISecretStore
{
    private const UnixFileMode UserOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly string _path;
    private readonly object _gate = new();

    public UserOnlyFileSecretStore(string directory) => _path = Path.Combine(directory, "secrets.json");

    public string? Get(string key)
    {
        lock (_gate)
        {
            return Read().GetValueOrDefault(key);
        }
    }

    public void Set(string key, string value)
    {
        lock (_gate)
        {
            var all = Read();
            all[key] = value;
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

    private void Write(Dictionary<string, string> all)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        string temp = _path + ".tmp";
        File.Delete(temp);
        // Created with the mode, so the secrets are never readable by others, not even for a moment.
        using (var stream = new FileStream(temp, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            UnixCreateMode = UserOnly,
        }))
        {
            JsonSerializer.Serialize(stream, all);
        }
        File.Move(temp, _path, overwrite: true);
        File.SetUnixFileMode(_path, UserOnly);
    }
}
