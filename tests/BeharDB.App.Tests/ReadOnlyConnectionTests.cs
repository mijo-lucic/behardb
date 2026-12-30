using BeharDB.App.ViewModels;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using BeharDB.Providers.ContractTests;

namespace BeharDB.App.Tests;

/// <summary>What a connection marked read-only turns off, and how it shows.</summary>
public class ReadOnlyConnectionTests
{
    private static readonly DbObjectNode Orders = new(DbObjectKind.Table, "orders", "shop");

    private readonly FakeDatabaseProvider _provider = new();
    private readonly ConnectionManager _manager;

    public ReadOnlyConnectionTests()
    {
        _provider.PrimaryKeys["orders"] = ["id"];
        _provider.Execute = (statement, _) => FakeTable.Page(statement, 3);
        _manager = new ConnectionManager(new ProviderRegistry([_provider]), new InMemoryProfileStore(), new InMemorySecretStore());
    }

    private static ConnectionProfile NewProfile(bool readOnly) => new()
    {
        Name = "live", ProviderId = "fake", Host = "db", Database = "app", ShowAllDatabases = true, ReadOnly = readOnly,
    };

    [Fact]
    public void Dialog_starts_writable_and_keeps_the_choice()
    {
        var dialog = new ConnectionDialogViewModel(_manager) { Name = "live" };
        Assert.False(dialog.BuildProfile(out _)!.ReadOnly);

        dialog.ReadOnly = true;
        var saved = dialog.BuildProfile(out _)!;

        Assert.True(saved.ReadOnly);
        Assert.True(new ConnectionDialogViewModel(_manager, saved).ReadOnly);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Commands_that_change_a_database_need_a_writable_connection(bool readOnly)
    {
        _manager.Save(NewProfile(readOnly));
        var main = new MainViewModel(_manager);
        var connection = (ConnectionNodeViewModel)main.Connections[0];
        await connection.EnsureLoadedAsync();
        main.SelectedNode = connection.Databases.First();

        Assert.Equal(readOnly, connection.IsReadOnly);
        Assert.Equal(!readOnly, main.RestoreCommand.CanExecute(null));
        Assert.Equal(!readOnly, main.CreateDatabaseCommand.CanExecute(null));
        Assert.Equal(!readOnly, main.DeleteDatabaseCommand.CanExecute(null));
        Assert.True(main.BackupCommand.CanExecute(null));
        Assert.True(main.NewQueryCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Table_rows_can_be_edited_only_on_a_writable_connection(bool readOnly)
    {
        var tab = new TableDataTabViewModel(Orders, NewProfile(readOnly), _manager);

        await tab.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(3, tab.Data!.Rows.Count);
        Assert.Equal(!readOnly, tab.ToggleEditModeCommand.CanExecute(null));
        Assert.Equal(readOnly, tab.StatusText.EndsWith(" Read-only connection.", StringComparison.Ordinal));
        Assert.Equal(readOnly ? "live · app · read-only" : "live · app", tab.ConnectionName);
    }

    [Fact]
    public async Task Making_a_connection_read_only_tells_about_open_tabs_that_can_still_write()
    {
        _manager.Save(NewProfile(readOnly: false));
        var main = new MainViewModel(_manager)
        {
            ShowConnectionDialog = dialog =>
            {
                dialog.ReadOnly = true;
                return Task.FromResult(dialog.BuildProfile(out _));
            },
        };
        main.SelectedNode = main.Connections[0];
        main.NewQueryCommand.Execute(null);

        await main.EditConnectionCommand.ExecuteAsync(null);
        Assert.Contains("1 tab(s) opened before can still change data", main.StatusText);

        main.Tabs[0].CloseCommand.Execute(null);
        main.NewQueryCommand.Execute(null);
        await main.EditConnectionCommand.ExecuteAsync(null);
        Assert.Equal("Saved connection live.", main.StatusText);
    }
}
