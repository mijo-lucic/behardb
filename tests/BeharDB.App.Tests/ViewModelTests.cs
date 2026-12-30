using BeharDB.App.ViewModels;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using BeharDB.Providers.ContractTests;

namespace BeharDB.App.Tests;

public class ViewModelTests
{
    private readonly FakeDatabaseProvider _provider = new();
    private readonly InMemorySecretStore _secrets = new();
    private readonly ConnectionManager _manager;

    public ViewModelTests()
    {
        _provider.Tree[""] = [new DbObjectNode(DbObjectKind.Schema, "public", HasChildren: true)];
        _provider.Tree["public"] =
        [
            new DbObjectNode(DbObjectKind.Table, "orders", "public"),
            new DbObjectNode(DbObjectKind.View, "big_orders", "public"),
        ];
        _manager = new ConnectionManager(new ProviderRegistry([_provider]), new InMemoryProfileStore(), _secrets);
    }

    private ConnectionProfile SaveProfile(string name = "dev")
    {
        var profile = new ConnectionProfile { Name = name, ProviderId = "fake", Host = "h", Port = 1, Password = "pw" };
        _manager.Save(profile);
        return _manager.GetProfiles().Single(p => p.Id == profile.Id);
    }

    // ---- object tree ----

    [Fact]
    public void Saved_connections_are_listed_in_their_order_but_not_connected_at_startup()
    {
        SaveProfile("b");
        SaveProfile("A");

        var main = new MainViewModel(_manager);

        Assert.Equal(["b", "A"], main.Connections.Select(c => c.Title));
        Assert.Equal(0, _provider.OpenCount);
        Assert.Equal("Loading…", Assert.Single(main.Connections[0].Children).Title);
    }

    [Fact]
    public async Task A_connection_moves_up_and_down_and_keeps_its_place_after_a_restart()
    {
        SaveProfile("STG");
        SaveProfile("PROD");
        SaveProfile("added later");
        var main = new MainViewModel(_manager);
        var later = main.Connections[2];

        main.SelectedNode = later;
        Assert.False(main.MoveConnectionDownCommand.CanExecute(null));
        main.MoveConnectionUpCommand.Execute(null);
        main.MoveConnectionUpCommand.Execute(null);

        Assert.Equal(["added later", "STG", "PROD"], main.Connections.Select(c => c.Title));
        Assert.Same(later, main.SelectedNode);
        Assert.False(main.MoveConnectionUpCommand.CanExecute(null));
        Assert.True(main.MoveConnectionDownCommand.CanExecute(null));
        Assert.Equal(["added later", "STG", "PROD"], new MainViewModel(_manager).Connections.Select(c => c.Title));

        // Only a connection moves, not a schema under it.
        var connection = (ConnectionNodeViewModel)main.Connections[1];
        connection.IsExpanded = true;
        await connection.EnsureLoadedAsync();
        main.SelectedNode = connection.Children[0];
        Assert.False(main.HasSelectedConnection);
        Assert.False(main.MoveConnectionUpCommand.CanExecute(null));
    }

    [Fact]
    public async Task Expanding_connects_once_and_loads_one_level_at_a_time()
    {
        SaveProfile();
        var main = new MainViewModel(_manager);
        var connection = (ConnectionNodeViewModel)main.Connections[0];

        connection.IsExpanded = true;
        await connection.EnsureLoadedAsync();

        var schema = Assert.Single(connection.Children);
        Assert.Equal(("public", "S"), (schema.Title, schema.Badge));
        Assert.Equal("Loading…", Assert.Single(schema.Children).Title);
        Assert.True(connection.IsConnected);
        Assert.Equal("pw", _provider.LastProfile!.Password);

        schema.IsExpanded = true;
        await schema.EnsureLoadedAsync();
        connection.IsExpanded = false;
        connection.IsExpanded = true;
        await connection.EnsureLoadedAsync();

        Assert.Equal([("orders", "T"), ("big_orders", "V")], schema.Children.Select(c => (c.Title, c.Badge)));
        Assert.Equal(1, _provider.OpenCount);
    }

    [Fact]
    public async Task Failed_connection_shows_the_error_and_expanding_again_retries()
    {
        SaveProfile();
        var main = new MainViewModel(_manager);
        var connection = (ConnectionNodeViewModel)main.Connections[0];
        _provider.FailWith = new InvalidOperationException("server is down");

        await connection.EnsureLoadedAsync();

        Assert.Equal(("server is down", "!"), (connection.Children[0].Title, connection.Children[0].Badge));
        Assert.Equal("dev: server is down", main.StatusText);
        Assert.False(connection.IsConnected);

        _provider.FailWith = null;
        await connection.EnsureLoadedAsync();

        Assert.Equal("public", Assert.Single(connection.Children).Title);
    }

    [Fact]
    public async Task Disconnect_closes_the_session_and_collapses_the_node()
    {
        SaveProfile();
        var main = new MainViewModel(_manager);
        var connection = (ConnectionNodeViewModel)main.Connections[0];
        connection.IsExpanded = true;
        await connection.EnsureLoadedAsync();
        main.SelectedNode = connection;

        await main.DisconnectCommand.ExecuteAsync(null);

        Assert.Equal(1, _provider.DisposeCount);
        Assert.False(connection.IsConnected);
        Assert.False(connection.IsExpanded);
        Assert.Equal("Loading…", Assert.Single(connection.Children).Title);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Connect_and_disconnect_are_offered_by_the_state_of_the_connection(bool showAll)
    {
        _manager.Save(new ConnectionProfile { Name = "dev", ProviderId = "fake", Host = "h", ShowAllDatabases = showAll });
        var main = new MainViewModel(_manager);
        main.SelectedNode = main.Connections[0];
        var changed = new List<string?>();
        main.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.Equal((true, false), (main.CanConnect, main.CanDisconnect));

        // A failed attempt leaves the node expanded, and Connect tries again.
        _provider.FailWith = new InvalidOperationException("server is down");
        await main.ConnectCommand.ExecuteAsync(null);
        Assert.Equal((true, false), (main.CanConnect, main.CanDisconnect));

        _provider.FailWith = null;
        await main.ConnectCommand.ExecuteAsync(null);
        Assert.Equal((false, true), (main.CanConnect, main.CanDisconnect));
        Assert.Contains(nameof(main.CanDisconnect), changed);

        changed.Clear();
        await main.DisconnectCommand.ExecuteAsync(null);
        Assert.Equal((true, false), (main.CanConnect, main.CanDisconnect));
        Assert.Contains(nameof(main.CanConnect), changed);
    }

    [Fact]
    public async Task Refresh_reloads_the_selected_node()
    {
        SaveProfile();
        var main = new MainViewModel(_manager);
        var connection = (ConnectionNodeViewModel)main.Connections[0];
        await connection.EnsureLoadedAsync();
        _provider.Tree[""] = [.. _provider.Tree[""], new DbObjectNode(DbObjectKind.Schema, "audit", HasChildren: true)];
        main.SelectedNode = connection;

        await main.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(["public", "audit"], connection.Children.Select(c => c.Title));
    }

    // ---- connection commands ----

    [Fact]
    public async Task New_connection_saves_what_the_dialog_returns()
    {
        var main = new MainViewModel(_manager)
        {
            ShowConnectionDialog = dialog =>
            {
                dialog.Name = "staging";
                dialog.Password = "pw2";
                return Task.FromResult(dialog.BuildProfile(out _));
            },
        };

        await main.NewConnectionCommand.ExecuteAsync(null);

        Assert.Equal("staging", Assert.Single(_manager.GetProfiles()).Name);
        Assert.Equal("pw2", Assert.Single(_secrets.Values).Value);
        Assert.Equal("staging", Assert.Single(main.Connections).Title);
        Assert.Same(main.Connections[0], main.SelectedNode);
    }

    [Fact]
    public async Task Cancelled_dialog_saves_nothing()
    {
        var main = new MainViewModel(_manager) { ShowConnectionDialog = _ => Task.FromResult<ConnectionProfile?>(null) };

        await main.NewConnectionCommand.ExecuteAsync(null);

        Assert.Empty(_manager.GetProfiles());
        Assert.Empty(main.Connections);
    }

    [Fact]
    public async Task Edit_keeps_the_same_profile_and_preloads_its_password()
    {
        var original = SaveProfile();
        string? preloaded = null;
        var main = new MainViewModel(_manager)
        {
            ShowConnectionDialog = dialog =>
            {
                preloaded = dialog.Password;
                dialog.Name = "renamed";
                return Task.FromResult(dialog.BuildProfile(out _));
            },
        };
        main.SelectedNode = main.Connections[0];

        await main.EditConnectionCommand.ExecuteAsync(null);

        Assert.Equal("pw", preloaded);
        var saved = Assert.Single(_manager.GetProfiles());
        Assert.Equal((original.Id, "renamed"), (saved.Id, saved.Name));
        Assert.Equal("renamed", Assert.Single(main.Connections).Title);
    }

    [Fact]
    public async Task Delete_asks_first_and_does_nothing_when_refused()
    {
        SaveProfile();
        bool answer = false;
        var main = new MainViewModel(_manager) { Confirm = _ => Task.FromResult(answer) };
        main.SelectedNode = main.Connections[0];

        await main.DeleteConnectionCommand.ExecuteAsync(null);
        Assert.Single(_manager.GetProfiles());

        answer = true;
        await main.DeleteConnectionCommand.ExecuteAsync(null);
        Assert.Empty(_manager.GetProfiles());
        Assert.Empty(main.Connections);
        Assert.Empty(_secrets.Values);
    }

    [Fact]
    public void Connection_commands_need_a_selected_connection()
    {
        SaveProfile();
        var main = new MainViewModel(_manager);

        Assert.False(main.EditConnectionCommand.CanExecute(null));
        Assert.False(main.RefreshCommand.CanExecute(null));

        main.SelectedNode = main.Connections[0];

        Assert.True(main.EditConnectionCommand.CanExecute(null));
        Assert.True(main.DeleteConnectionCommand.CanExecute(null));
        Assert.True(main.RefreshCommand.CanExecute(null));
    }

    // ---- connection dialog ----

    [Theory]
    [InlineData("", "localhost", "5432", "name")]
    [InlineData("dev", " ", "5432", "host")]
    [InlineData("dev", "localhost", "abc", "Port")]
    [InlineData("dev", "localhost", "70000", "Port")]
    public void Dialog_rejects_invalid_input(string name, string host, string port, string expectedInError)
    {
        var dialog = new ConnectionDialogViewModel(_manager) { Name = name, Host = host, Port = port };
        ConnectionProfile? saved = null;
        bool closed = false;
        dialog.CloseRequested += p => { saved = p; closed = true; };

        dialog.SaveCommand.Execute(null);

        Assert.False(closed);
        Assert.Null(saved);
        Assert.True(dialog.IsError);
        Assert.Contains(expectedInError, dialog.StatusText);
    }

    [Fact]
    public void Dialog_save_closes_with_the_typed_profile()
    {
        var dialog = new ConnectionDialogViewModel(_manager) { Name = " dev ", Host = "db", Port = "6000", Password = "pw" };
        ConnectionProfile? saved = null;
        dialog.CloseRequested += p => saved = p;

        dialog.SaveCommand.Execute(null);

        Assert.NotNull(saved);
        Assert.Equal(("dev", "fake", "db", 6000, "pw"), (saved.Name, saved.ProviderId, saved.Host, saved.Port, saved.Password));
    }

    [Fact]
    public void Dialog_offers_the_environments_and_starts_without_one()
    {
        var dialog = new ConnectionDialogViewModel(_manager) { Name = "dev" };

        Assert.Equal(["None", "Local", "Dev", "Testing", "Staging", "Production"], dialog.Environments.Select(e => e.Name));
        Assert.Equal("None", dialog.SelectedEnvironment.Name);
        Assert.Null(dialog.BuildProfile(out _)!.Environment);
    }

    [Fact]
    public async Task Editing_the_environment_saves_it_and_marks_the_connection_and_its_new_tabs()
    {
        SaveProfile();
        var preselected = new List<string>();
        string choice = "Production";
        var main = new MainViewModel(_manager)
        {
            ShowConnectionDialog = dialog =>
            {
                preselected.Add(dialog.SelectedEnvironment.Name);
                dialog.SelectedEnvironment = dialog.Environments.Single(e => e.Name == choice);
                return Task.FromResult(dialog.BuildProfile(out _));
            },
        };
        main.SelectedNode = main.Connections[0];
        Assert.Equal("", main.Connections[0].ConnectionEnvironment.Code);

        await main.EditConnectionCommand.ExecuteAsync(null);
        Assert.Equal("production", Assert.Single(_manager.GetProfiles()).Environment);
        Assert.Equal("PROD", Assert.Single(main.Connections).ConnectionEnvironment.Code);
        main.NewQueryCommand.Execute(null);
        Assert.Equal("PROD", main.SelectedTab!.ConnectionEnvironment.Code);

        choice = "None";
        await main.EditConnectionCommand.ExecuteAsync(null);
        Assert.Equal(["None", "Production"], preselected);
        Assert.Null(Assert.Single(_manager.GetProfiles()).Environment);
    }

    [Fact]
    public void Editing_keeps_the_options_that_the_dialog_does_not_show()
    {
        var profile = new ConnectionProfile
        {
            Name = "dev", ProviderId = "fake", Host = "db", Port = 5432,
            Options = new Dictionary<string, string> { ["SSL Mode"] = "Require" },
        };
        var dialog = new ConnectionDialogViewModel(_manager, profile) { Name = "renamed" };

        var edited = dialog.BuildProfile(out _)!;

        Assert.Equal("renamed", edited.Name);
        Assert.Equal("Require", edited.Options["SSL Mode"]);
        Assert.Empty(new ConnectionDialogViewModel(_manager) { Name = "new" }.BuildProfile(out _)!.Options);
    }

    [Fact]
    public void An_unknown_environment_shows_as_none()
    {
        _manager.Save(new ConnectionProfile { Name = "x", ProviderId = "fake", Environment = "moon" });

        Assert.Equal("None", Assert.Single(new MainViewModel(_manager).Connections).ConnectionEnvironment.Name);
    }

    [Fact]
    public async Task Dialog_test_reports_success_and_failure()
    {
        var dialog = new ConnectionDialogViewModel(_manager) { Name = "dev" };

        await dialog.TestCommand.ExecuteAsync(null);
        Assert.Equal(("Connected: Fake 1.0", false), (dialog.StatusText, dialog.IsError));

        _provider.FailWith = new InvalidOperationException("password authentication failed");
        await dialog.TestCommand.ExecuteAsync(null);
        Assert.Equal(("password authentication failed", true), (dialog.StatusText, dialog.IsError));
        Assert.False(dialog.IsBusy);
    }
}
