using System.Runtime.Versioning;
using BeharDB.Providers.Abstractions;
using BeharDB.Providers.ContractTests;
using BeharDB.Storage;

namespace BeharDB.Core.Tests;

[SupportedOSPlatform("windows")]
public sealed class ConnectionStorageTests : IDisposable
{
    private const string Secret = "s3cret-value";

    private readonly string _directory = Directory.CreateTempSubdirectory("behardb-tests-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static ConnectionProfile NewProfile(string? password = Secret) => new()
    {
        Name = "Orders (dev)",
        ProviderId = "fake",
        Host = "db.internal",
        Port = 5433,
        Database = "orders",
        Username = "app",
        Password = password,
        Options = new Dictionary<string, string> { ["SSL Mode"] = "Require" },
    };

    [Fact]
    public void Profiles_round_trip_through_the_json_file_without_the_password()
    {
        var profile = NewProfile();
        new JsonConnectionProfileStore(_directory).Save([profile]);

        var loaded = Assert.Single(new JsonConnectionProfileStore(_directory).Load());

        Assert.Equal(profile with { Password = null, Options = loaded.Options }, loaded);
        Assert.Equal("Require", loaded.Options["SSL Mode"]);
        Assert.DoesNotContain(Secret, File.ReadAllText(Path.Combine(_directory, "connections.json")));
    }

    [Fact]
    public void Missing_profile_file_means_no_profiles()
    {
        Assert.Empty(new JsonConnectionProfileStore(_directory).Load());
    }

    [Fact]
    public void Dpapi_store_round_trips_secrets_and_keeps_them_out_of_the_file()
    {
        new DpapiSecretStore(_directory).Set("k", Secret);

        var reopened = new DpapiSecretStore(_directory);
        Assert.Equal(Secret, reopened.Get("k"));
        Assert.Null(reopened.Get("other"));
        Assert.DoesNotContain(Secret, File.ReadAllText(Path.Combine(_directory, "secrets.json")));

        reopened.Remove("k");
        Assert.Null(new DpapiSecretStore(_directory).Get("k"));
    }

    [Fact]
    public async Task Manager_stores_the_password_apart_and_supplies_it_when_connecting()
    {
        var provider = new FakeDatabaseProvider();
        var secrets = new InMemorySecretStore();
        var manager = new ConnectionManager(new ProviderRegistry([provider]), new InMemoryProfileStore(), secrets);

        manager.Save(NewProfile());

        var saved = Assert.Single(manager.GetProfiles());
        Assert.Null(saved.Password);
        Assert.Equal(Secret, Assert.Single(secrets.Values).Value);

        await using var session = await manager.OpenSessionAsync(saved);
        Assert.Equal(Secret, provider.LastProfile!.Password);
    }

    [Fact]
    public void Saving_again_replaces_the_profile_and_an_empty_password_clears_the_secret()
    {
        var secrets = new InMemorySecretStore();
        var manager = new ConnectionManager(new ProviderRegistry([]), new InMemoryProfileStore(), secrets);
        var profile = NewProfile();
        manager.Save(profile);

        manager.Save(profile with { Name = "Renamed", Password = "" });

        Assert.Equal("Renamed", Assert.Single(manager.GetProfiles()).Name);
        Assert.Empty(secrets.Values);
    }

    [Fact]
    public void Delete_removes_the_profile_and_its_secret()
    {
        var secrets = new InMemorySecretStore();
        var manager = new ConnectionManager(new ProviderRegistry([]), new InMemoryProfileStore(), secrets);
        var profile = NewProfile();
        manager.Save(profile);

        manager.Delete(profile);

        Assert.Empty(manager.GetProfiles());
        Assert.Empty(secrets.Values);
    }
}
