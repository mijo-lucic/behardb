using System.Text.Json;
using System.Text.Json.Serialization;
using BeharDB.Providers.Abstractions;

namespace BeharDB.Storage;

public interface IConnectionProfileStore
{
    IReadOnlyList<ConnectionProfile> Load();

    void Save(IEnumerable<ConnectionProfile> profiles);
}

/// <summary>
/// Keeps connection profiles in connections.json. Passwords are never written here;
/// they belong in an <see cref="ISecretStore"/>.
/// </summary>
public sealed class JsonConnectionProfileStore : IConnectionProfileStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _path;

    public JsonConnectionProfileStore(string directory) => _path = Path.Combine(directory, "connections.json");

    public IReadOnlyList<ConnectionProfile> Load()
    {
        if (!File.Exists(_path))
        {
            return [];
        }

        using var stream = File.OpenRead(_path);
        return JsonSerializer.Deserialize<List<ConnectionProfile>>(stream, Options) ?? [];
    }

    public void Save(IEnumerable<ConnectionProfile> profiles)
    {
        var withoutSecrets = profiles.Select(p => p with { Password = null }).ToList();
        AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(withoutSecrets, Options));
    }
}

internal static class AtomicFile
{
    /// <summary>Writes through a temporary file so a crash never leaves a half-written file.</summary>
    public static void WriteAllText(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        File.WriteAllText(temp, content);
        File.Move(temp, path, overwrite: true);
    }
}
