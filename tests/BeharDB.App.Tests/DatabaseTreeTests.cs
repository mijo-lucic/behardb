using BeharDB.App.ViewModels;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using BeharDB.Providers.ContractTests;

namespace BeharDB.App.Tests;

/// <summary>A connection that lists every database of its server, and deleting and restoring databases.</summary>
public sealed class DatabaseTreeTests : IDisposable
{
    private readonly FakeDatabaseProvider _provider = new();
    private readonly ConnectionManager _manager;
    private readonly List<string> _questions = [];
    private readonly string _folder = Directory.CreateTempSubdirectory("behardb-db-").FullName;
    private bool _answer = true;

    public DatabaseTreeTests()
    {
        _provider.Tree[""] = [new DbObjectNode(DbObjectKind.Schema, "public", HasChildren: true)];
        _provider.Tree["public"] = [new DbObjectNode(DbObjectKind.Table, "orders", "public")];
        _manager = new ConnectionManager(new ProviderRegistry([_provider]), new InMemoryProfileStore(), new InMemorySecretStore());
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private (MainViewModel Main, ConnectionNodeViewModel Connection) Create(bool showAll = true)
    {
        _manager.Save(new ConnectionProfile
        {
            Name = "local", ProviderId = "fake", Host = "localhost", Database = "app", Password = "pw", ShowAllDatabases = showAll,
        });
        var main = new MainViewModel(_manager)
        {
            Confirm = q =>
            {
                _questions.Add(q);
                return Task.FromResult(_answer);
            },
        };
        return (main, (ConnectionNodeViewModel)main.Connections[0]);
    }

    private static async Task<DatabaseNodeViewModel> ExpandAsync(ConnectionNodeViewModel connection, string database)
    {
        connection.IsExpanded = true;
        await connection.EnsureLoadedAsync();
        var node = connection.Databases.Single(d => d.Database == database);
        node.IsExpanded = true;
        await node.EnsureLoadedAsync();
        return node;
    }

    [Fact]
    public async Task Show_all_databases_lists_each_with_a_session_of_its_own()
    {
        var (_, connection) = Create();

        var node = await ExpandAsync(connection, "postgres");

        Assert.Equal(["app", "postgres"], connection.Children.Select(c => c.Title));
        Assert.Equal("postgres", _provider.LastProfile?.Database);
        Assert.Equal("pw", _provider.LastProfile?.Password);
        Assert.Equal("public", Assert.Single(node.Children).Title);
        Assert.True(connection.IsConnected);
    }

    [Fact]
    public async Task Without_the_option_the_connection_lists_its_own_database()
    {
        var (main, connection) = Create(showAll: false);
        connection.IsExpanded = true;
        await connection.EnsureLoadedAsync();

        Assert.Equal("public", Assert.Single(connection.Children).Title);
        main.SelectedNode = connection;
        Assert.False(main.IsDatabaseSelected);
        Assert.False(main.DeleteDatabaseCommand.CanExecute(null));
    }

    [Fact]
    public async Task Completion_borrows_only_the_selected_databases_session()
    {
        _provider.Dialect = new BeharDB.Providers.PostgreSql.PostgreSqlDialect();
        var (main, connection) = Create();
        var db = await ExpandAsync(connection, "postgres");
        main.SelectedNode = db.Children[0];
        main.NewQueryCommand.Execute(null);
        var tab = Assert.IsType<QueryTabViewModel>(main.SelectedTab);
        var service = Assert.IsType<SqlCompletionService>(tab.GetCompletionService());
        Assert.True(service.HasCatalog);
        main.SelectedNode = await ExpandAsync(connection, "app");
        await main.RefreshCommand.ExecuteAsync(null);
        Assert.Same(service, tab.GetCompletionService());
        await db.DisconnectAsync();
        Assert.False(tab.GetCompletionService()!.HasCatalog);
        await db.EnsureLoadedAsync();
        Assert.True(tab.GetCompletionService()!.HasCatalog);
        Assert.Empty(_provider.Executed);
    }

    [Fact]
    public async Task Queries_and_tables_open_on_the_database_they_are_in()
    {
        var (main, connection) = Create();
        var node = await ExpandAsync(connection, "postgres");
        var schema = node.Children[0];
        schema.IsExpanded = true;
        await schema.EnsureLoadedAsync();

        main.SelectedNode = schema.Children[0];
        main.NewQueryCommand.Execute(null);
        main.OpenTableDataCommand.Execute(null);
        main.OpenTableDataCommand.Execute(null);

        Assert.Equal(2, main.Tabs.Count);
        Assert.All(main.Tabs, t => Assert.Equal("postgres", t.Profile.Database));
        Assert.Equal("local · postgres", main.Tabs[0].ConnectionName);
    }

    [Fact]
    public async Task Deleting_a_database_asks_first_and_keeps_the_connection()
    {
        var (main, connection) = Create();
        var node = await ExpandAsync(connection, "app");
        main.SelectedNode = node;
        Assert.True(main.DeleteDatabaseCommand.CanExecute(null));

        await main.DeleteDatabaseCommand.ExecuteAsync(null);

        Assert.Contains("Delete the database \"app\" on localhost", Assert.Single(_questions));
        var (profile, database) = Assert.Single(_provider.Dropped);
        Assert.Equal(("app", "pw"), (database, profile.Password));
        Assert.Equal(["postgres"], connection.Children.Select(c => c.Title));
        Assert.Same(connection, main.SelectedNode);
        Assert.Single(main.Connections);
        Assert.Equal("Deleted the database app.", main.StatusText);
    }

    [Fact]
    public async Task Declining_deletes_nothing_and_a_refusal_is_shown()
    {
        var (main, connection) = Create();
        main.SelectedNode = await ExpandAsync(connection, "app");

        _answer = false;
        await main.DeleteDatabaseCommand.ExecuteAsync(null);
        Assert.Empty(_provider.Dropped);

        _answer = true;
        _provider.FailWith = new InvalidOperationException("Could not delete the database app: must be owner of database app");
        await main.DeleteDatabaseCommand.ExecuteAsync(null);
        Assert.Equal("Could not delete the database app: must be owner of database app", main.StatusText);
    }

    [Fact]
    public async Task Restore_from_a_database_goes_into_it_and_lists_the_databases_again()
    {
        var (main, connection) = Create();
        var node = await ExpandAsync(connection, "postgres");
        main.SelectedNode = node;
        string file = Path.Combine(_folder, "b.sql");
        File.WriteAllText(file, "select 1;");
        RestoreDialogViewModel? shown = null;
        main.ShowRestoreDialog = async dialog =>
        {
            shown = dialog;
            dialog.FilePath = file;
            dialog.Database = "copy";
            dialog.Confirm = _ => Task.FromResult(true);
            await dialog.RestoreCommand.ExecuteAsync(null);
            return "Restored.";
        };
        _provider.Databases.Add("copy");

        await main.RestoreCommand.ExecuteAsync(null);

        Assert.NotNull(shown);
        Assert.Equal("copy", Assert.Single(_provider.Restores).Request.Database);
        Assert.Equal(["app", "copy", "postgres"], connection.Children.Select(c => c.Title));
        Assert.Equal("Restored.", main.StatusText);
    }

    [Fact]
    public async Task Restore_can_replace_the_database_and_then_reconnects()
    {
        var (main, connection) = Create(showAll: false);
        connection.IsExpanded = true;
        await connection.EnsureLoadedAsync();
        main.SelectedNode = connection;
        string file = Path.Combine(_folder, "b.sql");
        File.WriteAllText(file, "select 1;");
        string? question = null;
        main.ShowRestoreDialog = async dialog =>
        {
            Assert.Equal("app", dialog.Database);
            dialog.FilePath = file;
            dialog.ReplaceDatabase = true;
            dialog.Confirm = q =>
            {
                question = q;
                return Task.FromResult(true);
            };
            await dialog.RestoreCommand.ExecuteAsync(null);
            return "Restored.";
        };

        await main.RestoreCommand.ExecuteAsync(null);
        await connection.EnsureLoadedAsync();

        Assert.True(Assert.Single(_provider.Restores).Request.ReplaceDatabase);
        Assert.StartsWith("Delete the database \"app\"", question);
        Assert.Equal(2, _provider.OpenCount);
        Assert.Equal(1, _provider.DisposeCount);
        Assert.Equal("public", Assert.Single(connection.Children).Title);
    }

    [Fact]
    public async Task Creating_a_database_asks_for_its_name_and_selects_it()
    {
        var (main, connection) = Create();
        main.SelectedNode = connection;
        string? prompt = null;
        main.AskText = p =>
        {
            prompt = p;
            return Task.FromResult<string?>("  micromap-dev ");
        };

        Assert.True(main.CanCreateDatabase);
        await main.CreateDatabaseCommand.ExecuteAsync(null);

        Assert.Equal("Name of the new database on localhost:", prompt);
        Assert.Equal(["app", "micromap-dev", "postgres"], connection.Children.Select(c => c.Title));
        Assert.Equal("micromap-dev", Assert.IsType<DatabaseNodeViewModel>(main.SelectedNode).Database);
        Assert.Equal("Created the database micromap-dev.", main.StatusText);
    }

    [Fact]
    public async Task Creating_shows_a_refusal_and_cancelling_creates_nothing()
    {
        var (main, connection) = Create();
        main.SelectedNode = await ExpandAsync(connection, "app");

        main.AskText = _ => Task.FromResult<string?>(null);
        await main.CreateDatabaseCommand.ExecuteAsync(null);
        Assert.Equal(["app", "postgres"], _provider.Databases);

        main.AskText = _ => Task.FromResult<string?>("app");
        await main.CreateDatabaseCommand.ExecuteAsync(null);
        Assert.Equal("Could not create the database app: database \"app\" already exists", main.StatusText);
    }

    [Fact]
    public void Create_database_needs_a_connection_that_lists_them_all()
    {
        var (main, connection) = Create(showAll: false);
        main.SelectedNode = connection;

        Assert.False(main.CanCreateDatabase);
        Assert.False(main.CreateDatabaseCommand.CanExecute(null));
    }

    [Fact]
    public void Connection_dialog_keeps_the_option()
    {
        var profile = new ConnectionProfile { Name = "x", ProviderId = "fake", Host = "h", ShowAllDatabases = true };
        var dialog = new ConnectionDialogViewModel(_manager, profile);
        Assert.True(dialog.ShowAllDatabases);

        dialog.ShowAllDatabases = false;
        Assert.False(dialog.BuildProfile(out _)!.ShowAllDatabases);
    }
}
