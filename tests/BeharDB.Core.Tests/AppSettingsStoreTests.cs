using BeharDB.Storage;

namespace BeharDB.Core.Tests;

public sealed class AppSettingsStoreTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("behardb-tests-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Settings_round_trip_through_the_json_file()
    {
        var store = new JsonAppSettingsStore(_directory);
        Assert.Equal(new AppSettings(), store.Load());

        store.Save(new AppSettings("dark", "ocean"));

        Assert.Equal(new AppSettings("dark", "ocean"), new JsonAppSettingsStore(_directory).Load());
    }

    [Fact]
    public void A_broken_file_gives_the_defaults()
    {
        File.WriteAllText(Path.Combine(_directory, "settings.json"), "{ not json");

        Assert.Equal(new AppSettings("system", "behar"), new JsonAppSettingsStore(_directory).Load());
    }
}
