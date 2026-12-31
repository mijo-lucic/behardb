using BeharDB.App.ViewModels;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using BeharDB.Providers.ContractTests;

namespace BeharDB.App.Tests;

/// <summary>The tree closes a session nobody uses, keeps what it shows, and connects again when needed.</summary>
public class IdleConnectionTests
{
    private readonly FakeDatabaseProvider _provider = new();
    private readonly ConnectionManager _manager;

    private static int SweepsToClose => (int)(MainViewModel.IdleConnectionLimit / MainViewModel.IdleSweepInterval);

    public IdleConnectionTests()
    {
        _provider.Tree[""] = [new DbObjectNode(DbObjectKind.Schema, "public", HasChildren: true)];
        _provider.Tree["public"] = [new DbObjectNode(DbObjectKind.Table, "orders", "public")];
        _manager = new ConnectionManager(new ProviderRegistry([_provider]), new InMemoryProfileStore(), new InMemorySecretStore());
    }

    private async Task<(MainViewModel Main, ConnectionNodeViewModel Connection)> ExpandAsync(bool showAll = false)
    {
        _manager.Save(new ConnectionProfile { Name = "shop", ProviderId = "fake", Database = "app", ShowAllDatabases = showAll });
        var main = new MainViewModel(_manager);
        var connection = (ConnectionNodeViewModel)main.Connections[0];
        connection.IsExpanded = true;
        await connection.EnsureLoadedAsync();
        return (main, connection);
    }

    private static async Task SweepAsync(MainViewModel main, int times)
    {
        for (int i = 0; i < times; i++)
        {
            await main.CloseIdleConnectionsAsync();
        }
    }

    private static async Task ExpandAsync(TreeNodeViewModel node)
    {
        node.IsExpanded = true;
        await node.EnsureLoadedAsync();
    }

    [Fact]
    public async Task A_connection_left_unused_is_closed_and_the_tree_connects_again_when_needed()
    {
        var (main, connection) = await ExpandAsync();

        await SweepAsync(main, SweepsToClose - 1);
        Assert.True(connection.IsConnected);

        await main.CloseIdleConnectionsAsync();

        Assert.False(connection.IsConnected);
        Assert.Equal(1, _provider.DisposeCount);
        Assert.Equal("Closed the connection to shop, unused for 15 minutes. The tree connects again when needed.", main.StatusText);
        // The tree shows what it showed.
        Assert.True(connection.IsExpanded);
        var schema = Assert.Single(connection.Children);
        Assert.Equal("public", schema.Title);

        await ExpandAsync(schema);

        Assert.Equal("orders", Assert.Single(schema.Children).Title);
        Assert.True(connection.IsConnected);
        Assert.Equal(2, _provider.OpenCount);
    }

    [Fact]
    public async Task Using_the_tree_starts_the_count_again()
    {
        var (main, connection) = await ExpandAsync();

        await SweepAsync(main, SweepsToClose - 1);
        await ExpandAsync(connection.Children[0]);
        await SweepAsync(main, SweepsToClose - 1);

        Assert.True(connection.IsConnected);
        Assert.Equal(0, _provider.DisposeCount);
        await main.CloseIdleConnectionsAsync();
        Assert.False(connection.IsConnected);
    }

    [Fact]
    public async Task Each_database_of_a_server_is_closed_on_its_own()
    {
        var (main, connection) = await ExpandAsync(showAll: true);
        var app = connection.Databases.Single(d => d.Database == "app");
        var postgres = connection.Databases.Single(d => d.Database == "postgres");
        await ExpandAsync(app);
        await ExpandAsync(postgres);

        await SweepAsync(main, SweepsToClose - 1);
        await ExpandAsync(app.Children[0]);
        await main.CloseIdleConnectionsAsync();

        Assert.True(app.IsConnected);
        Assert.False(postgres.IsConnected);
        Assert.True(connection.IsConnected);
        Assert.Equal("Closed the connection to postgres on shop, unused for 15 minutes. The tree connects again when needed.", main.StatusText);
    }

    [Fact]
    public async Task A_query_tab_gets_its_suggestions_back_after_an_idle_close_but_not_after_a_disconnect()
    {
        _provider.Dialect = new BeharDB.Providers.PostgreSql.PostgreSqlDialect();
        var (main, connection) = await ExpandAsync();
        main.SelectedNode = connection.Children[0];
        main.NewQueryCommand.Execute(null);
        var tab = Assert.IsType<QueryTabViewModel>(main.SelectedTab);
        Assert.True(tab.GetCompletionService()!.HasCatalog);

        await SweepAsync(main, SweepsToClose);
        Assert.False(connection.IsConnected);

        // The first suggestions come without the catalog, and connecting again brings it for the next.
        Assert.False(tab.GetCompletionService()!.HasCatalog);
        Assert.True(tab.GetCompletionService()!.HasCatalog);
        Assert.Equal(2, _provider.OpenCount);

        await connection.DisconnectAsync();
        Assert.False(tab.GetCompletionService()!.HasCatalog);
        Assert.False(tab.GetCompletionService()!.HasCatalog);
        Assert.Equal(2, _provider.OpenCount);
    }

    [Fact]
    public async Task Typing_in_a_query_tab_keeps_the_catalog_it_borrows_open()
    {
        _provider.Dialect = new BeharDB.Providers.PostgreSql.PostgreSqlDialect();
        var (main, connection) = await ExpandAsync();
        main.SelectedNode = connection.Children[0];
        main.NewQueryCommand.Execute(null);
        var tab = Assert.IsType<QueryTabViewModel>(main.SelectedTab);

        for (int i = 0; i < 3; i++)
        {
            await SweepAsync(main, SweepsToClose - 1);
            Assert.True(tab.GetCompletionService()!.HasCatalog);
        }

        Assert.True(connection.IsConnected);
        Assert.Equal(1, _provider.OpenCount);
    }

    [Fact]
    public async Task A_connection_is_marked_with_a_plug_and_its_databases_with_DB()
    {
        var (_, connection) = await ExpandAsync(showAll: true);

        Assert.True(connection.IsConnection);
        Assert.Equal("", connection.Badge);
        Assert.All(connection.Databases, d => Assert.Equal((false, "DB"), (d.IsConnection, d.Badge)));
        await ExpandAsync(connection.Databases.First());
        Assert.False(connection.Databases.First().Children[0].IsConnection);
    }
    [Fact]
    public async Task The_plug_shows_whether_the_connection_is_open()
    {
        var (main, connection) = await ExpandAsync();
        var changes = new List<string?>();
        connection.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        Assert.True(connection.IsOpen);

        await SweepAsync(main, SweepsToClose);
        Assert.False(connection.IsOpen);
        await ExpandAsync(connection.Children[0]);
        Assert.True(connection.IsOpen);
        await connection.DisconnectAsync();
        Assert.False(connection.IsOpen);

        Assert.Equal(3, changes.Count(c => c == nameof(TreeNodeViewModel.IsOpen)));
    }

    [Fact]
    public async Task With_all_databases_the_plug_is_open_while_any_database_is()
    {
        var (main, connection) = await ExpandAsync(showAll: true);
        var app = connection.Databases.Single(d => d.Database == "app");
        var changes = new List<string?>();
        connection.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        // Listing the databases holds no connection.
        Assert.False(connection.IsOpen);
        Assert.False(app.IsOpen);

        await ExpandAsync(app);
        Assert.True(app.IsOpen);
        Assert.True(connection.IsOpen);

        await SweepAsync(main, SweepsToClose);
        Assert.False(app.IsOpen);
        Assert.False(connection.IsOpen);
        Assert.Equal(2, changes.Count(c => c == nameof(TreeNodeViewModel.IsOpen)));
    }
}
