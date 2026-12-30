using BeharDB.Providers.Abstractions;
using BeharDB.Providers.ContractTests;
using BeharDB.Storage;

namespace BeharDB.Core.Tests;

public class ReadOnlyConnectionTests
{
    private readonly FakeDatabaseProvider _provider = new();
    private readonly ConnectionManager _manager;

    public ReadOnlyConnectionTests() =>
        _manager = new ConnectionManager(new ProviderRegistry([_provider]), new InMemoryProfileStore(), new InMemorySecretStore());

    private static ConnectionProfile NewProfile(bool readOnly = true) => new() { Name = "live", ProviderId = "fake", ReadOnly = readOnly };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Every_statement_of_a_script_asks_the_server_to_refuse_changes(bool readOnly)
    {
        await using var session = await _manager.OpenSessionAsync(NewProfile(readOnly));

        await foreach (var _ in QueryRunner.RunScriptAsync(session, _provider.Dialect, "one; two"))
        {
            Assert.Equal(readOnly, _provider.LastOptions?.ReadOnly ?? false);
        }

        Assert.Equal(["one", "two"], _provider.Executed);
    }

    [Fact]
    public async Task Options_cannot_lift_it_and_are_otherwise_kept()
    {
        await using var session = await _manager.OpenSessionAsync(NewProfile());

        await foreach (var _ in session.Queries.ExecuteAsync(new SqlStatement("x"), new ExecuteOptions { ReadOnly = false, BatchSize = 7 }))
        {
        }

        Assert.Equal(new ExecuteOptions { ReadOnly = true, BatchSize = 7 }, _provider.LastOptions);
    }

    [Fact]
    public async Task Rows_are_not_saved()
    {
        await using var session = await _manager.OpenSessionAsync(NewProfile());

        var failure = await session.Writer.SaveAsync(new TableChanges("shop", "orders", [new RowInsert([])]));

        Assert.Equal("The connection is read-only.", failure?.Message);
        Assert.Empty(_provider.Saves);
    }

    [Fact]
    public async Task Cancelling_and_closing_reach_the_session()
    {
        var session = await _manager.OpenSessionAsync(NewProfile());

        await session.Queries.CancelAsync();
        await session.DisposeAsync();

        Assert.Equal((1, 1), (_provider.CancelCount, _provider.DisposeCount));
    }

    [Fact]
    public async Task Databases_are_not_restored_created_or_deleted_but_can_be_listed_and_backed_up()
    {
        var profile = NewProfile();
        string file = Path.GetTempFileName();
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await _manager.RestoreAsync(profile, new RestoreRequest(file, "app")));
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await _manager.CreateDatabaseAsync(profile, "new"));
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await _manager.DropDatabaseAsync(profile, "app"));
            await _manager.BackupAsync(profile, new BackupRequest(file, BackupFormat.PlainSql));
        }
        finally
        {
            File.Delete(file);
        }

        Assert.Empty(_provider.Restores);
        Assert.Empty(_provider.Dropped);
        Assert.Equal(["app", "postgres"], await _manager.ListDatabasesAsync(profile));
        Assert.Single(_provider.Backups);
    }

    [Fact]
    public void The_profile_file_keeps_it_and_one_saved_before_it_existed_is_writable()
    {
        string directory = Directory.CreateTempSubdirectory("behardb-tests-").FullName;
        try
        {
            var store = new JsonConnectionProfileStore(directory);
            store.Save([NewProfile()]);
            Assert.True(Assert.Single(store.Load()).ReadOnly);

            File.WriteAllText(Path.Combine(directory, "connections.json"), """[{ "Name": "old", "ProviderId": "fake" }]""");
            Assert.False(Assert.Single(store.Load()).ReadOnly);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
