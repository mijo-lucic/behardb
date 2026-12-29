#pragma warning disable CS8425 // test iterators take the fake's cancel token as a plain argument
using System.Text.RegularExpressions;
using BeharDB.App.ViewModels;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using BeharDB.Providers.ContractTests;

namespace BeharDB.App.Tests;

public class TableDataTabTests
{
    private static readonly DbObjectNode Orders = new(DbObjectKind.Table, "orders", "shop");

    private readonly FakeDatabaseProvider _provider = new();
    private readonly ConnectionManager _manager;
    private readonly ConnectionProfile _profile = new() { Name = "dev", ProviderId = "fake" };

    public TableDataTabTests()
    {
        _provider.Tree[""] = [new DbObjectNode(DbObjectKind.Schema, "shop", HasChildren: true)];
        _provider.Tree["shop"] = [Orders, new DbObjectNode(DbObjectKind.View, "big_orders", "shop")];
        _provider.PrimaryKeys["orders"] = ["id"];
        _provider.Execute = (statement, _) => FakeTable.Page(statement, 1200);
        _manager = new ConnectionManager(new ProviderRegistry([_provider]), new InMemoryProfileStore(), new InMemorySecretStore());
        _manager.Save(_profile);
    }

    private TableDataTabViewModel NewTab() => new(Orders, _profile, _manager);

    private async Task<TableDataTabViewModel> LoadedTab()
    {
        var tab = NewTab();
        await tab.RefreshCommand.ExecuteAsync(null);
        return tab;
    }

    private static (object? First, object? Last) Ids(TableDataTabViewModel tab) => (tab.Data!.Rows[0][0], tab.Data.Rows[^1][0]);

    // ---- paging ----

    [Fact]
    public async Task First_load_shows_the_first_page_in_key_order()
    {
        var tab = await LoadedTab();

        Assert.Equal(["page shop.orders order [id] limit 501 offset 0"], _provider.Executed);
        Assert.Equal((1, 500), Ids(tab));
        Assert.StartsWith("Rows 1–500, more available.", tab.StatusText);
        Assert.DoesNotContain("primary key", tab.StatusText);
        Assert.False(tab.PreviousPageCommand.CanExecute(null));
        Assert.True(tab.NextPageCommand.CanExecute(null));
    }

    [Fact]
    public async Task Next_and_previous_stop_at_the_ends()
    {
        var tab = await LoadedTab();
        var data = tab.Data;

        await tab.NextPageCommand.ExecuteAsync(null);
        await tab.NextPageCommand.ExecuteAsync(null);

        Assert.Equal((1001, 1200), Ids(tab));
        Assert.StartsWith($"Rows {1001:N0}–{1200:N0}.", tab.StatusText);
        Assert.False(tab.NextPageCommand.CanExecute(null));
        Assert.Same(data, tab.Data); // the grid keeps its column widths

        await tab.PreviousPageCommand.ExecuteAsync(null);
        await tab.PreviousPageCommand.ExecuteAsync(null);

        Assert.Equal((1, 500), Ids(tab));
        Assert.False(tab.PreviousPageCommand.CanExecute(null));
        Assert.Equal(1, _provider.OpenCount);
    }

    [Fact]
    public async Task Refresh_stays_on_the_page_and_picks_up_changed_columns_and_key()
    {
        var tab = await LoadedTab();
        await tab.NextPageCommand.ExecuteAsync(null);
        _provider.PrimaryKeys["orders"] = ["code"];
        _provider.Execute = (statement, _) => FakeTable.Page(statement, 1200, new ColumnInfo("code", "integer", typeof(int)));

        await tab.RefreshCommand.ExecuteAsync(null);

        Assert.Equal("page shop.orders order [code] limit 501 offset 500", _provider.Executed[^1]);
        Assert.Equal("code", Assert.Single(tab.Data!.Columns).Name);
    }

    [Fact]
    public async Task Paging_without_a_primary_key_warns_that_rows_may_repeat()
    {
        _provider.PrimaryKeys.Clear();

        var tab = await LoadedTab();

        Assert.EndsWith("No primary key, so rows may repeat or be missing between pages.", tab.StatusText);
    }

    [Fact]
    public async Task Empty_table_shows_its_columns_and_says_so()
    {
        _provider.Execute = (statement, _) => FakeTable.Page(statement, 0);

        var tab = await LoadedTab();

        Assert.Single(tab.Data!.Columns);
        Assert.Empty(tab.Data.Rows);
        Assert.StartsWith("No rows.", tab.StatusText);
    }

    // ---- sorting ----

    [Fact]
    public async Task Sorting_a_column_goes_ascending_descending_then_back_to_key_order()
    {
        var tab = await LoadedTab();
        _provider.Executed.Clear();

        foreach (var expected in new[] { new SortColumn("total"), new SortColumn("total", Descending: true), null })
        {
            await tab.SortCommand.ExecuteAsync("total");
            Assert.Equal(expected, tab.Data!.Sort);
        }

        Assert.Equal(
            ["order [total,id]", "order [total desc,id]", "order [id]"],
            _provider.Executed.Select(sql => sql[sql.IndexOf("order [")..sql.IndexOf(" limit")]));
    }

    [Fact]
    public async Task Sorting_returns_to_the_first_page_and_paging_and_refresh_keep_the_order()
    {
        var tab = await LoadedTab();
        await tab.NextPageCommand.ExecuteAsync(null);

        await tab.SortCommand.ExecuteAsync("total");
        await tab.NextPageCommand.ExecuteAsync(null);
        await tab.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(
            [
                "page shop.orders order [total,id] limit 501 offset 0",
                "page shop.orders order [total,id] limit 501 offset 500",
                "page shop.orders order [total,id] limit 501 offset 500",
            ],
            _provider.Executed[^3..]);
    }

    [Fact]
    public async Task Another_column_starts_ascending_and_a_key_column_is_not_listed_twice()
    {
        var tab = await LoadedTab();
        await tab.SortCommand.ExecuteAsync("total");

        await tab.SortCommand.ExecuteAsync("id");
        Assert.Contains("order [id] ", _provider.Executed[^1]);
        await tab.SortCommand.ExecuteAsync("id");
        Assert.Contains("order [id desc] ", _provider.Executed[^1]);
    }

    [Fact]
    public async Task Column_that_cannot_be_sorted_keeps_the_rows_page_and_order()
    {
        var tab = await LoadedTab();
        await tab.SortCommand.ExecuteAsync("total");
        await tab.NextPageCommand.ExecuteAsync(null);
        _provider.Execute = (_, _) => FakeTable.Fail("could not identify an ordering operator for type json");

        await tab.SortCommand.ExecuteAsync("details");

        Assert.Equal("could not identify an ordering operator for type json", tab.ErrorText);
        Assert.Equal(new SortColumn("total"), tab.Data!.Sort);
        Assert.Equal((501, 1000), Ids(tab));

        _provider.Execute = (statement, _) => FakeTable.Page(statement, 1200);
        await tab.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("page shop.orders order [total,id] limit 501 offset 500", _provider.Executed[^1]);
    }

    // ---- filtering ----

    [Fact]
    public async Task Filter_starts_at_the_first_page_and_stays_while_paging_sorting_and_refreshing()
    {
        var tab = await LoadedTab();
        await tab.NextPageCommand.ExecuteAsync(null);
        _provider.Executed.Clear();
        tab.FilterText = "  total > 5 ";
        Assert.Empty(_provider.Executed); // typing alone does nothing

        await tab.ApplyFilterCommand.ExecuteAsync(null);
        Assert.StartsWith("Rows 1–500, more available where total > 5.", tab.StatusText);
        await tab.NextPageCommand.ExecuteAsync(null);
        await tab.SortCommand.ExecuteAsync("total");
        await tab.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(
            [
                "page shop.orders where total > 5 order [id] limit 501 offset 0",
                "page shop.orders where total > 5 order [id] limit 501 offset 500",
                "page shop.orders where total > 5 order [total,id] limit 501 offset 0",
                "page shop.orders where total > 5 order [total,id] limit 501 offset 0",
            ],
            _provider.Executed);
    }

    [Fact]
    public async Task Clear_removes_the_filter_and_keeps_the_sort()
    {
        var tab = await LoadedTab();
        Assert.False(tab.ClearFilterCommand.CanExecute(null));
        await tab.SortCommand.ExecuteAsync("total");
        tab.FilterText = "total > 5";
        await tab.ApplyFilterCommand.ExecuteAsync(null);

        await tab.ClearFilterCommand.ExecuteAsync(null);

        Assert.Equal("", tab.FilterText);
        Assert.Equal("page shop.orders order [total,id] limit 501 offset 0", _provider.Executed[^1]);
        Assert.False(tab.ClearFilterCommand.CanExecute(null));
    }

    [Fact]
    public async Task Blank_filter_shows_all_rows()
    {
        var tab = await LoadedTab();
        tab.FilterText = "   ";

        await tab.ApplyFilterCommand.ExecuteAsync(null);

        Assert.DoesNotContain("where", _provider.Executed[^1]);
    }

    [Fact]
    public async Task Rejected_filter_keeps_the_typed_text_and_pages_on_with_the_filter_of_the_rows_shown()
    {
        var tab = await LoadedTab();
        tab.FilterText = "total > 5";
        await tab.ApplyFilterCommand.ExecuteAsync(null);
        _provider.Execute = (_, _) => FakeTable.Fail("column \"totl\" does not exist");
        tab.FilterText = "totl > 9";

        await tab.ApplyFilterCommand.ExecuteAsync(null);

        Assert.Equal("column \"totl\" does not exist", tab.ErrorText);
        Assert.Equal("totl > 9", tab.FilterText);
        Assert.Equal((1, 500), Ids(tab));

        _provider.Execute = (statement, _) => FakeTable.Page(statement, 1200);
        await tab.NextPageCommand.ExecuteAsync(null);
        Assert.Contains("where total > 5 order", _provider.Executed[^1]);
    }

    // ---- errors and cancelling ----

    [Fact]
    public async Task Failed_page_keeps_the_rows_and_the_position()
    {
        var tab = await LoadedTab();
        _provider.Execute = (_, _) => FakeTable.Fail("permission denied for table orders");

        await tab.NextPageCommand.ExecuteAsync(null);

        Assert.True(tab.HasError);
        Assert.Equal("permission denied for table orders", tab.ErrorText);
        Assert.Equal((1, 500), Ids(tab));
        Assert.False(tab.IsRunning);

        _provider.Execute = (statement, _) => FakeTable.Page(statement, 1200);
        await tab.NextPageCommand.ExecuteAsync(null);

        Assert.False(tab.HasError);
        Assert.Equal((501, 1000), Ids(tab));
        Assert.Equal(1, _provider.OpenCount); // a statement error does not cost the session
    }

    [Fact]
    public async Task Failed_connection_is_reported_and_refresh_reconnects()
    {
        _provider.FailWith = new InvalidOperationException("no route to host");
        var tab = await LoadedTab();

        Assert.Equal("no route to host", tab.ErrorText);
        Assert.Equal("Connection failed.", tab.StatusText);

        _provider.FailWith = null;
        await tab.RefreshCommand.ExecuteAsync(null);

        Assert.False(tab.HasError);
        Assert.Equal(500, tab.Data!.Rows.Count);
    }

    [Fact]
    public async Task Cancel_stops_the_page_query()
    {
        var started = new TaskCompletionSource();
        _provider.Execute = (_, cancel) => FakeTable.Hang(started, cancel);
        var tab = NewTab();
        var loading = tab.RefreshCommand.ExecuteAsync(null);
        await started.Task;
        Assert.False(tab.RefreshCommand.CanExecute(null));
        Assert.False(tab.SortCommand.CanExecute("id"));

        await tab.CancelCommand.ExecuteAsync(null);
        await loading.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("Cancelled.", tab.StatusText);
        Assert.False(tab.HasError);
        Assert.True(tab.RefreshCommand.CanExecute(null));
    }

    [Fact]
    public async Task Cancel_works_while_still_connecting()
    {
        _provider.OpenGate = new TaskCompletionSource().Task;
        var tab = NewTab();
        var loading = tab.RefreshCommand.ExecuteAsync(null);

        await tab.CancelCommand.ExecuteAsync(null);
        await loading.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("Cancelled.", tab.StatusText);
        Assert.Empty(_provider.Executed);
    }

    [Fact]
    public async Task Closing_during_a_load_cancels_it_and_closes_the_session()
    {
        var started = new TaskCompletionSource();
        _provider.Execute = (_, cancel) => FakeTable.Hang(started, cancel);
        var tab = NewTab();
        var loading = tab.RefreshCommand.ExecuteAsync(null);
        await started.Task;

        await tab.DisposeAsync();
        await loading.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, _provider.CancelCount);
        Assert.Equal(1, _provider.DisposeCount);
    }

    [Fact]
    public async Task Closing_a_query_tab_while_it_connects_does_not_leak_the_session()
    {
        var gate = new TaskCompletionSource();
        _provider.OpenGate = gate.Task;
        var tab = new QueryTabViewModel("dev 1", _profile, _manager) { SqlText = "select 1" };
        var running = tab.RunCommand.ExecuteAsync(null);

        await tab.DisposeAsync();
        gate.SetResult();
        await running.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal((1, 1), (_provider.OpenCount, _provider.DisposeCount));
        Assert.Empty(_provider.Executed);
    }

    // ---- opening from the tree ----

    private async Task<(MainViewModel Main, TreeNodeViewModel Schema)> ExpandedTree()
    {
        var main = new MainViewModel(_manager);
        await main.Connections[0].EnsureLoadedAsync();
        var schema = main.Connections[0].Children[0];
        await schema.EnsureLoadedAsync();
        return (main, schema);
    }

    [Fact]
    public async Task Only_tables_and_views_can_be_opened()
    {
        var (main, schema) = await ExpandedTree();

        Assert.False(main.OpenTableDataCommand.CanExecute(null)); // nothing selected
        Assert.False(main.OpenTableDataCommand.CanExecute(main.Connections[0]));
        Assert.False(main.OpenTableDataCommand.CanExecute(schema));
        Assert.All(schema.Children, node => Assert.True(main.OpenTableDataCommand.CanExecute(node)));

        main.SelectedNode = schema.Children[0];
        Assert.True(main.OpenTableDataCommand.CanExecute(null));
    }

    [Fact]
    public async Task Opening_the_same_table_again_selects_its_tab_even_after_a_tree_refresh()
    {
        var (main, schema) = await ExpandedTree();
        main.OpenTableDataCommand.Execute(schema.Children[0]);
        var first = main.SelectedTab;
        main.OpenTableDataCommand.Execute(schema.Children[1]);
        Assert.Equal(["orders", "big_orders"], main.Tabs.Select(t => t.Title));

        await schema.RefreshAsync();
        main.OpenTableDataCommand.Execute(schema.Children[0]);

        Assert.Equal(2, main.Tabs.Count);
        Assert.Same(first, main.SelectedTab);
    }

    [Fact]
    public async Task Table_opens_in_a_new_tab_after_its_connection_was_edited()
    {
        var (main, schema) = await ExpandedTree();
        main.OpenTableDataCommand.Execute(schema.Children[0]);
        main.ShowConnectionDialog = _ => Task.FromResult<ConnectionProfile?>(_profile with { Host = "other" });
        main.SelectedNode = main.Connections[0];
        await main.EditConnectionCommand.ExecuteAsync(null);
        await main.Connections[0].EnsureLoadedAsync();
        await main.Connections[0].Children[0].EnsureLoadedAsync();

        main.OpenTableDataCommand.Execute(main.Connections[0].Children[0].Children[0]);

        Assert.Equal([null, "other"], main.Tabs.Select(t => t.Profile.Host));
    }
}

/// <summary>Scripted answers to the fake dialect's page query.</summary>
internal static partial class FakeTable
{
    [GeneratedRegex(@"limit (\d+) offset (\d+)$")]
    private static partial Regex PageClause { get; }

    /// <summary>A table with one column holding 1, 2, … up to the row count.</summary>
    public static async IAsyncEnumerable<QueryEvent> Page(SqlStatement statement, int rowCount, ColumnInfo? column = null)
    {
        await Task.Yield();
        var match = PageClause.Match(statement.Text);
        int limit = int.Parse(match.Groups[1].Value), offset = int.Parse(match.Groups[2].Value);
        yield return new ResultSetStarted([column ?? new ColumnInfo("id", "integer", typeof(int))]);
        yield return new RowBatch(Enumerable.Range(1, rowCount).Skip(offset).Take(limit).Select(i => new object?[] { i }).ToList());
        yield return new StatementCompleted(0, TimeSpan.FromMilliseconds(3));
    }

    public static async IAsyncEnumerable<QueryEvent> Fail(string message)
    {
        await Task.Yield();
        yield return new QueryFailed(message, "42501", null);
    }

    public static async IAsyncEnumerable<QueryEvent> Hang(TaskCompletionSource started, CancellationToken cancel)
    {
        started.SetResult();
        await Task.Delay(Timeout.Infinite, cancel).ContinueWith(_ => { }, TaskScheduler.Default);
        yield return new QueryFailed("canceling statement due to user request", "57014", null);
    }
}
