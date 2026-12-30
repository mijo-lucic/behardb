using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using BeharDB.Providers.ContractTests;

namespace BeharDB.Providers.PostgreSql.Tests;

/// <summary>Scripts on a connection marked read-only, run as the query tab runs them, by a superuser.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Integration")]
public class PostgreSqlReadOnlyConnectionTests(PostgreSqlFixture fixture)
{
    private const string ReadOnlyTransaction = "25006";

    private async Task<IDbSession> OpenReadOnlyAsync()
    {
        await using (var writable = await fixture.OpenSessionAsync())
        {
            foreach (string sql in new[]
            {
                "drop schema if exists guarded cascade",
                "create schema guarded",
                "create table guarded.items (n int)",
                "insert into guarded.items select generate_series(1, 10)",
                "create sequence guarded.seq",
                "create function guarded.clear() returns int language plpgsql as 'begin delete from guarded.items; return 1; end'",
                "create procedure guarded.commit_and_clear() language plpgsql as 'begin commit; set transaction read write; delete from guarded.items; commit; end'",
            })
            {
                Assert.IsType<StatementCompleted>((await writable.Queries.RunAsync(sql))[^1]);
            }
        }

        var manager = new ConnectionManager(new ProviderRegistry([fixture.Provider]), new InMemoryProfileStore(), new InMemorySecretStore());
        var profile = fixture.Profile with { ReadOnly = true };
        manager.Save(profile);
        return await manager.OpenSessionAsync(profile);
    }

    private async Task<List<QueryEvent>> RunScriptAsync(IDbSession session, string script)
    {
        var events = new List<QueryEvent>();
        await foreach (var e in QueryRunner.RunScriptAsync(session, fixture.Provider.Dialect, script))
        {
            events.Add(e.Event);
        }
        return events;
    }

    private async Task<object?> ScalarAsync(string sql)
    {
        await using var session = await fixture.OpenSessionAsync();
        return Assert.Single((await session.Queries.RunAsync(sql)).OfType<RowBatch>()).Rows[0][0];
    }

    [Theory]
    [InlineData("insert into guarded.items values (11)")]
    [InlineData("update guarded.items set n = 0")]
    [InlineData("delete from guarded.items")]
    [InlineData("truncate guarded.items")]
    [InlineData("drop table guarded.items")]
    [InlineData("create table guarded.other (n int)")]
    [InlineData("select guarded.clear()")]
    [InlineData("select nextval('guarded.seq')")]
    [InlineData("explain analyze delete from guarded.items")]
    // Ways to leave the read-only transaction, or to make the next one writable.
    [InlineData("commit; delete from guarded.items")]
    [InlineData("rollback; begin read write; delete from guarded.items; commit")]
    [InlineData("commit and chain; delete from guarded.items")]
    [InlineData("set transaction read write; delete from guarded.items")]
    [InlineData("set default_transaction_read_only = off; delete from guarded.items")]
    [InlineData("set session characteristics as transaction read write; delete from guarded.items")]
    public async Task Script_cannot_change_data(string script)
    {
        await using var session = await OpenReadOnlyAsync();

        var events = await RunScriptAsync(session, script);

        Assert.Equal(ReadOnlyTransaction, Assert.IsType<QueryFailed>(events[^1]).SqlState);
        Assert.Equal(10L, await ScalarAsync("select count(*) from guarded.items"));
    }

    [Theory]
    [InlineData("call guarded.commit_and_clear()")]
    [InlineData("do $$ begin commit; set transaction read write; delete from guarded.items; commit; end $$")]
    [InlineData("alter system set work_mem = '5MB'")] // allowed in a read-only transaction, but in none of ours
    [InlineData("select E'\\''; delete from guarded.items; --'")] // our own splitter takes this for one statement
    public async Task Script_cannot_get_around_the_transaction(string script)
    {
        await using var session = await OpenReadOnlyAsync();

        Assert.IsType<QueryFailed>((await RunScriptAsync(session, script))[^1]);

        Assert.Equal(10L, await ScalarAsync("select count(*) from guarded.items"));
        Assert.Equal(0L, await ScalarAsync("select count(*) from pg_file_settings where name = 'work_mem' and sourcefile like '%auto.conf'"));
    }

    [Fact]
    public async Task Script_can_read_and_its_settings_last()
    {
        await using var session = await OpenReadOnlyAsync();

        var events = await RunScriptAsync(session, "-- where to look\nset search_path to guarded; begin; select count(*) from items; commit; show search_path");

        Assert.DoesNotContain(events, e => e is QueryFailed);
        Assert.Equal([10L, "guarded"], events.OfType<RowBatch>().Select(b => b.Rows[0][0]));

        var reset = await RunScriptAsync(session, "reset search_path; show search_path");
        Assert.Equal("\"$user\", public", Assert.Single(reset.OfType<RowBatch>()).Rows[0][0]);
    }

    [Fact]
    public async Task Tree_and_keys_can_be_read()
    {
        await using var session = await OpenReadOnlyAsync();

        var schemas = await session.Metadata.GetChildrenAsync(null);
        var items = Assert.Single(await session.Metadata.GetChildrenAsync(schemas.Single(s => s.Name == "guarded")));

        Assert.Equal("items", items.Name);
        Assert.Empty(await session.Metadata.GetPrimaryKeyAsync(items));
    }
}
