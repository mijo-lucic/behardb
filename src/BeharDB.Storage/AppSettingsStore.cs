using System.Text.Json;

namespace BeharDB.Storage;

/// <summary>Preferences of the app itself, kept apart from connections.</summary>
/// <param name="Theme">system (follow the system setting), light or dark.</param>
/// <param name="ColorScheme">The id of a colour scheme, such as behar or ocean.</param>
/// <param name="SavedDataNoticeSeen">True once the user has read where BeharDB keeps its data, on a system that does not ask at uninstall.</param>
public sealed record AppSettings(string Theme = "system", string ColorScheme = "behar", bool SavedDataNoticeSeen = false);

public interface IAppSettingsStore
{
    AppSettings Load();

    void Save(AppSettings settings);
}

/// <summary>Keeps <see cref="AppSettings"/> in settings.json. A missing or unreadable file gives the defaults.</summary>
public sealed class JsonAppSettingsStore : IAppSettingsStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private readonly string _path;

    public JsonAppSettingsStore(string directory) => _path = Path.Combine(directory, "settings.json");

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), Options) ?? new AppSettings();
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            // Preferences are not worth failing to start over.
        }
        return new AppSettings();
    }

    public void Save(AppSettings settings) => AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(settings, Options));
}

/// <summary>Keeps settings in memory only: for tests and for a build that has nowhere to write.</summary>
public sealed class InMemoryAppSettingsStore(AppSettings? settings = null) : IAppSettingsStore
{
    private AppSettings _settings = settings ?? new AppSettings();

    public AppSettings Load() => _settings;

    public void Save(AppSettings settings) => _settings = settings;
}
