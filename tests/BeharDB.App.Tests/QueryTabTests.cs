#pragma warning disable CS8425 // test iterators take the fake's cancel token as a plain argument
using BeharDB.App.ViewModels;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using BeharDB.Providers.ContractTests;

namespace BeharDB.App.Tests;

public class QueryTabTests
{
    private static readonly ColumnInfo[] TwoColumns =
        [new("id", "integer", typeof(int)), new("name", "text", typeof(string))];

    private readonly FakeDatabaseProvider _provider = new();
    private readonly ConnectionManager _manager;
    private readonly ConnectionProfile _profile = new() { Name = "dev", ProviderId = "fake" };

    public QueryTabTests()
    {
        _manager = new ConnectionManager(new ProviderRegistry([_provider]), new InMemoryProfileStore(), new InMemorySecretStore());
        _manager.Save(_profile);
    }

    private QueryTabViewModel NewTab(string sql) => new("dev 1", _profile, _manager) { SqlText = sql };

    private static async IAsyncEnumerable<QueryEvent> Events(params QueryEvent[] events)
    {
        foreach (var e in events)
        {
            await Task.Yield();
            yield return e;
        }
    }

    private static RowBatch Rows(int from, int count) =>
        new(Enumerable.Range(from, count).Select(i => new object?[] { i, $"n{i}" }).ToList());

    [Fact]
    public async Task Run_streams_batches_into_one_result_and_reports_the_count()
    {
        _provider.Execute = (_, _) => Events(
            new ResultSetStarted(TwoColumns), Rows(1, 1000), Rows(1001, 500),
            new StatementCompleted(0, TimeSpan.FromMilliseconds(12)));
        var tab = NewTab("select * from t");

        await tab.RunCommand.ExecuteAsync(null);

        var result = Assert.Single(tab.Results);
        Assert.Same(result, tab.SelectedResult);
        Assert.Equal(["id", "name"], result.Columns.Select(c => c.Name));
        Assert.Equal(1500, result.Rows.Count);
        Assert.Equal([1500, "n1500"], result.Rows[^1].Loaded);
        Assert.False(result.IsTruncated);
        Assert.Equal($"[1] {1500:N0} rows in 12 ms", tab.Messages);
        Assert.StartsWith("Done in", tab.StatusText);
        Assert.False(tab.IsRunning);
        Assert.Equal(1, _provider.OpenCount);
    }

    [Fact]
    public async Task Script_runs_statement_by_statement_with_a_result_tab_per_result_set()
    {
        _provider.Execute = (statement, _) => statement.Text.StartsWith("select")
            ? Events(new ResultSetStarted(TwoColumns), Rows(1, 2), new StatementCompleted(0, TimeSpan.Zero))
            : Events(new StatementCompleted(3, TimeSpan.Zero));
        var tab = NewTab("update t set x = 1; select 1; select 2");

        await tab.RunCommand.ExecuteAsync(null);

        Assert.Equal(["update t set x = 1", "select 1", "select 2"], _provider.Executed);
        Assert.Equal(["Result 1", "Result 2"], tab.Results.Select(r => r.Title));
        Assert.Equal(
            ["[1] 3 rows affected in 0 ms", "[2] 2 rows in 0 ms", "[3] 2 rows in 0 ms"],
            tab.Messages.Split(Environment.NewLine));
    }

    [Fact]
    public async Task Selected_text_runs_instead_of_the_whole_script()
    {
        var tab = NewTab("delete from t; select 1");
        tab.GetSelectedText = () => "select 1";

        await tab.RunCommand.ExecuteAsync(null);

        Assert.Equal(["select 1"], _provider.Executed);
    }

    [Fact]
    public async Task Blank_script_runs_nothing_and_does_not_connect()
    {
        var tab = NewTab("  \n ");

        await tab.RunCommand.ExecuteAsync(null);

        Assert.Equal("Nothing to run.", tab.StatusText);
        Assert.Equal(0, _provider.OpenCount);
    }

    [Fact]
    public async Task Failed_statement_is_reported_with_its_position_and_stops_the_script()
    {
        _provider.Execute = (_, _) => Events(new QueryFailed("syntax error at or near \"frm\"", "42601", 10));
        var tab = NewTab("select 1 frm x; select 2");

        await tab.RunCommand.ExecuteAsync(null);

        Assert.Equal(["select 1 frm x"], _provider.Executed);
        Assert.Equal("[1] Error at character 10: syntax error at or near \"frm\"", tab.Messages);
        Assert.StartsWith("Failed after", tab.StatusText);
        Assert.Empty(tab.Results);
    }

    [Fact]
    public async Task Row_limit_stops_loading_and_cancels_the_statement_on_the_server()
    {
        _provider.Execute = (_, cancel) => UntilCancelled(cancel);
        var tab = NewTab("select * from huge; select 2");
        tab.MaxRows = 250;

        await tab.RunCommand.ExecuteAsync(null);

        var result = Assert.Single(tab.Results);
        Assert.Equal(250, result.Rows.Count);
        Assert.True(result.IsTruncated);
        Assert.Equal(1, _provider.CancelCount);
        Assert.Equal(["select * from huge"], _provider.Executed);
        Assert.Contains("Stopped after 250 rows", tab.Messages);
        Assert.DoesNotContain("Error", tab.Messages);
        Assert.StartsWith("Stopped at the row limit", tab.StatusText);

        static async IAsyncEnumerable<QueryEvent> UntilCancelled(CancellationToken cancel)
        {
            yield return new ResultSetStarted(TwoColumns);
            for (int from = 1; !cancel.IsCancellationRequested; from += 100)
            {
                await Task.Yield();
                yield return Rows(from, 100);
            }
            yield return new QueryFailed("canceling statement due to user request", "57014", null);
        }
    }

    [Fact]
    public async Task Cancel_stops_a_running_statement()
    {
        var started = new TaskCompletionSource();
        _provider.Execute = (_, cancel) => Sleep(cancel);
        var tab = NewTab("select pg_sleep(60)");

        var running = tab.RunCommand.ExecuteAsync(null);
        await started.Task;
        Assert.True(tab.IsRunning);
        Assert.False(tab.RunCommand.CanExecute(null));
        Assert.True(tab.CancelCommand.CanExecute(null));

        await tab.CancelCommand.ExecuteAsync(null);
        await running;

        Assert.False(tab.IsRunning);
        Assert.StartsWith("Cancelled after", tab.StatusText);
        Assert.Contains("canceling statement", tab.Messages);
        Assert.False(tab.CancelCommand.CanExecute(null));

        async IAsyncEnumerable<QueryEvent> Sleep(CancellationToken cancel)
        {
            started.SetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, cancel);
            }
            catch (OperationCanceledException)
            {
            }
            yield return new QueryFailed("canceling statement due to user request", "57014", null);
        }
    }

    [Fact]
    public async Task Connection_failure_is_reported_and_the_next_run_reconnects()
    {
        _provider.FailWith = new InvalidOperationException("server is down");
        var tab = NewTab("select 1");

        await tab.RunCommand.ExecuteAsync(null);
        Assert.Equal(("Error: server is down", "Connection failed."), (tab.Messages, tab.StatusText));

        _provider.FailWith = null;
        await tab.RunCommand.ExecuteAsync(null);
        Assert.Equal("[1] 0 rows affected in 0 ms", tab.Messages);
    }

    [Fact]
    public async Task Running_again_replaces_the_previous_results()
    {
        _provider.Execute = (_, _) => Events(new ResultSetStarted(TwoColumns), Rows(1, 1), new StatementCompleted(0, TimeSpan.Zero));
        var tab = NewTab("select 1");

        await tab.RunCommand.ExecuteAsync(null);
        await tab.RunCommand.ExecuteAsync(null);

        Assert.Single(tab.Results);
        Assert.Single(tab.Messages.Split(Environment.NewLine));
        Assert.Equal(1, _provider.OpenCount); // the tab keeps its session between runs
    }

    // ---- tabs in the main window ----

    [Fact]
    public async Task Completion_tracks_the_original_connection_and_invalidates_on_refresh_run_and_disconnect()
    {
        _provider.Dialect = new BeharDB.Providers.PostgreSql.PostgreSqlDialect();
        _manager.Save(new ConnectionProfile { Name = "other", ProviderId = "fake" });
        var main = new MainViewModel(_manager);
        var node = (ConnectionNodeViewModel)main.Connections[0];
        main.SelectedNode = node;
        main.NewQueryCommand.Execute(null);
        var first = (QueryTabViewModel)main.SelectedTab!;
        main.SelectedNode = main.Connections[1];
        await main.SelectedNode.EnsureLoadedAsync();
        Assert.False(first.GetCompletionService()!.HasCatalog);
        Assert.Equal(1, _provider.OpenCount);
        await node.EnsureLoadedAsync();
        var borrowed = Assert.IsType<SqlCompletionService>(first.GetCompletionService());
        Assert.True(borrowed.HasCatalog);
        main.SelectedNode = node;
        await main.RefreshCommand.ExecuteAsync(null);
        Assert.NotSame(borrowed, first.GetCompletionService());
        main.NewQueryCommand.Execute(null);
        var other = (QueryTabViewModel)main.SelectedTab!;
        var cached = other.GetCompletionService();
        first.SqlText = "select 1";
        await first.RunCommand.ExecuteAsync(null);
        Assert.NotSame(cached, other.GetCompletionService());
        await node.DisconnectAsync();
        Assert.False(other.GetCompletionService()!.HasCatalog);
        Assert.True(first.GetCompletionService()!.HasCatalog); // still has its own execution session
        await node.EnsureLoadedAsync();
        Assert.True(other.GetCompletionService()!.HasCatalog);
    }

    [Fact]
    public async Task New_query_opens_a_tab_on_the_connection_of_the_selected_node()
    {
        _provider.Tree[""] = [new DbObjectNode(DbObjectKind.Schema, "public")];
        var main = new MainViewModel(_manager);
        Assert.False(main.NewQueryCommand.CanExecute(null));
        Assert.True(main.HasNoTabs);

        var connection = (ConnectionNodeViewModel)main.Connections[0];
        await connection.EnsureLoadedAsync();
        main.SelectedNode = connection.Children[0]; // a schema inside the connection
        main.NewQueryCommand.Execute(null);
        main.NewQueryCommand.Execute(null);

        Assert.Equal(["dev 1", "dev 2"], main.Tabs.Select(t => t.Title));
        Assert.Same(main.Tabs[1], main.SelectedTab);
        Assert.Equal("dev", main.SelectedTab!.ConnectionName);
        Assert.False(main.HasNoTabs);
    }

    [Fact]
    public async Task Closing_a_tab_removes_it_and_closes_its_session()
    {
        var main = new MainViewModel(_manager);
        main.SelectedNode = main.Connections[0];
        main.NewQueryCommand.Execute(null);
        var tab = (QueryTabViewModel)main.SelectedTab!;
        tab.SqlText = "select 1";
        await tab.RunCommand.ExecuteAsync(null);

        tab.CloseCommand.Execute(null);

        Assert.Empty(main.Tabs);
        Assert.Equal(1, _provider.DisposeCount);
    }

    // ---- cell text ----

    [Fact]
    public void Cells_are_formatted_without_regard_to_the_machine_culture()
    {
        var previous = Thread.CurrentThread.CurrentCulture;
        Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
        try
        {
            Assert.Equal("NULL", CellFormatter.Format(null));
            Assert.Equal("1234.5", CellFormatter.Format(1234.5m));
            Assert.Equal("true", CellFormatter.Format(true));
            Assert.Equal("2026-12-28", CellFormatter.Format(new DateTime(2026, 12, 28)));
            Assert.Equal("2026-12-28 13:05:09.5", CellFormatter.Format(new DateTime(2026, 12, 28, 13, 5, 9, 500)));
            Assert.Equal("\\xDEAD", CellFormatter.Format(new byte[] { 0xDE, 0xAD }));
            Assert.Equal("{1,NULL,3}", CellFormatter.Format(new int?[] { 1, null, 3 }));
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previous;
        }
    }
}
