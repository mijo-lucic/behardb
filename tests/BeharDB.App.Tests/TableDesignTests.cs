using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BeharDB.App.ViewModels;
using BeharDB.App.Views;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using BeharDB.Providers.ContractTests;
using BeharDB.Providers.PostgreSql;

namespace BeharDB.App.Tests;

[Collection(AvaloniaTestCollection.Name)]
public partial class TableDesignTests(AvaloniaTestSession avalonia)
{
    private sealed class Provider : IDatabaseProvider, ITableDesignProvider, IDatabaseAdmin
    {
        private readonly PostgreSqlProvider _planner = new();
        public FakeDatabaseProvider Fake { get; } = new();
        public string Id => Fake.Id;
        public string DisplayName => Fake.DisplayName;
        public ProviderCapabilities Capabilities => Fake.Capabilities;
        public ISqlDialect Dialect => Fake.Dialect;
        public IReadOnlyList<string> ColumnTypes => _planner.ColumnTypes;
        public List<TableChangePlan> Applied { get; } = [];
        public Exception? Failure { get; set; }
        public bool FailReload { get; set; }

        /// <summary>What the server has instead, once a change was attempted.</summary>
        public Func<TableStructure, TableStructure>? ChangedElsewhere { get; set; }
        public IReadOnlyList<string> DefaultExpressions => _planner.DefaultExpressions;

        public Task<DesignChoices> ReadChoicesAsync(ConnectionProfile profile, CancellationToken ct = default) =>
            Task.FromResult(new DesignChoices(["archive", "shop"], ["clerk", "owner"],
            [
                new(8, "shop", "customers", [new(1, "id", "bigint")]),
                new(9, "shop", "areas", [new(1, "region", "text"), new(2, "code", "text")]),
            ]));
        public Task? Gate { get; set; }

        public Task<IDbSession> OpenSessionAsync(ConnectionProfile profile, CancellationToken ct = default) =>
            Fake.OpenSessionAsync(profile, ct);

        public Task<ServerInfo> TestConnectionAsync(ConnectionProfile profile, CancellationToken ct = default) =>
            Fake.TestConnectionAsync(profile, ct);

        public Task<IReadOnlyList<string>> ListDatabasesAsync(ConnectionProfile profile, CancellationToken ct = default) =>
            Fake.ListDatabasesAsync(profile, ct);

        public Task CreateDatabaseAsync(ConnectionProfile profile, string database, CancellationToken ct = default) =>
            Fake.CreateDatabaseAsync(profile, database, ct);

        public Task DropDatabaseAsync(ConnectionProfile profile, string database, CancellationToken ct = default) =>
            Fake.DropDatabaseAsync(profile, database, ct);

        public Task<TableStructure> ReadStructureAsync(ConnectionProfile profile, string schema, string? table,
            CancellationToken ct = default)
        {
            if (FailReload && Applied.Count > 0) throw new InvalidOperationException("Offline");
            var target = new DesignTarget(profile.Database!, 1, "designer", schema, 2, 63);
            if (table == null) return Task.FromResult(new TableStructure(target, null, 0, null, null, [], [], []));
            var structure = new TableStructure(target, table, 3, "owner", null,
                [new(1, "id", "bigint", false, 1, null, "Identity by default", null),
                 new(2, "customer", "text", true, 0, null, null, null)],
                [new(17, "orders_pkey", "PRIMARY KEY (id)", true) { Kind = ConstraintKind.PrimaryKey }], ["index shop.orders_pkey"]);
            return Task.FromResult(Applied.Count > 0 && ChangedElsewhere != null ? ChangedElsewhere(structure) : structure);
        }

        public TableChangePlan PlanChanges(TableStructure baseline, TableDraft draft) =>
            _planner.PlanChanges(baseline, draft);

        public async Task ApplyChangesAsync(ConnectionProfile profile, TableChangePlan plan, CancellationToken ct = default)
        {
            Applied.Add(plan);
            if (Gate != null) await Gate.WaitAsync(ct);
            if (Failure != null) throw Failure;
        }
    }

    private readonly Provider _provider = new();
    private readonly ConnectionProfile _profile = new() { Name = "Store", ProviderId = "fake", Database = "app", Environment = "dev" };

    private ConnectionManager Manager(bool readOnly = false)
    {
        _provider.Fake.Tree[""] = [new(DbObjectKind.Schema, "shop", HasChildren: true)];
        _provider.Fake.Tree["shop"] = [new(DbObjectKind.Table, "orders", "shop")];
        var manager = new ConnectionManager(new ProviderRegistry([_provider]), new InMemoryProfileStore(), new InMemorySecretStore());
        manager.Save(_profile with { ReadOnly = readOnly });
        return manager;
    }

    private static async Task<MainViewModel> BrowserAsync(ConnectionManager manager)
    {
        var main = new MainViewModel(manager);
        var connection = Assert.Single(main.Connections);
        await connection.EnsureLoadedAsync();
        var schema = Assert.Single(connection.Children);
        await schema.EnsureLoadedAsync();
        main.SelectedNode = schema;
        return main;
    }

    [Fact]
    public async Task Reuses_design_and_invalidates_review_on_edit()
    {
        var main = await BrowserAsync(Manager());
        main.SelectedNode = Assert.Single(main.SelectedNode!.Children);
        main.OpenDesignCommand.Execute(null);
        var tab = Assert.IsType<TableDesignTabViewModel>(main.SelectedTab);
        await tab.ReloadCommand.ExecutionTask!;
        Assert.Contains("orders_pkey", tab.Catalog);
        Assert.False(tab.HasUnsavedChanges);
        main.OpenDesignCommand.Execute(null);
        Assert.Same(tab, Assert.Single(main.Tabs));
        tab.Columns[1].Name = "buyer";
        tab.ReviewCommand.Execute(null);
        Assert.True(tab.ApplyCommand.CanExecute(null));
        Assert.Contains("RENAME COLUMN", tab.Preview);
        tab.Columns[1].Name = "account";
        Assert.False(tab.ApplyCommand.CanExecute(null));
        Assert.Empty(tab.Preview);
        Assert.False(await tab.ConfirmCloseAsync());
        tab.ReviewCommand.Execute(null);
        tab.ExportCommand.Execute(null);
        Assert.Equal(tab.Preview, Assert.IsType<QueryTabViewModel>(main.SelectedTab).SqlText);
        Assert.Empty(_provider.Applied);
        await tab.ApplyCommand.ExecuteAsync(null);
        Assert.Contains("account", Assert.Single(_provider.Applied).Sql);
        Assert.False(tab.HasUnsavedChanges);
        Assert.Empty(tab.Preview);
    }

    [Fact]
    public async Task Open_row_edits_block_apply_and_a_successful_design_invalidates_old_rows()
    {
        var manager = Manager();
        ItemsTable.AddTo(_provider.Fake);
        _provider.Fake.Tree["shop"] = [ItemsTable.Node];
        var main = await BrowserAsync(manager);
        main.SelectedNode = Assert.Single(main.SelectedNode!.Children);
        main.OpenTableDataCommand.Execute(null);
        var rows = Assert.IsType<TableDataTabViewModel>(main.SelectedTab);
        await rows.RefreshCommand.ExecutionTask!;
        await rows.ToggleEditModeCommand.ExecuteAsync(null);
        rows.AddRowCommand.Execute(null);
        Assert.True(rows.HasUnsavedChanges);
        rows.DesignCommand.Execute(null);
        var design = Assert.IsType<TableDesignTabViewModel>(main.SelectedTab);
        await design.ReloadCommand.ExecutionTask!;
        design.Columns[1].Name = "buyer";
        design.ReviewCommand.Execute(null);
        await design.ApplyCommand.ExecuteAsync(null);
        Assert.Empty(_provider.Applied);
        Assert.True(rows.HasUnsavedChanges);
        rows.DiscardCommand.Execute(null);
        await design.ApplyCommand.ExecuteAsync(null);
        Assert.Single(_provider.Applied);
        Assert.False(rows.AddRowCommand.CanExecute(null));
        Assert.Contains("Refresh", rows.StatusText);
        await rows.RefreshCommand.ExecuteAsync(null);
        Assert.True(rows.AddRowCommand.CanExecute(null));
    }

    [Fact]
    public async Task Design_uses_the_selected_database_even_after_tree_selection_changes()
    {
        var manager = Manager();
        manager.Save(_profile with { ShowAllDatabases = true });
        var main = new MainViewModel(manager);
        var root = Assert.Single(main.Connections);
        await root.EnsureLoadedAsync();
        var other = root.Children.Single(n => n.Title == "postgres");
        await other.EnsureLoadedAsync();
        main.SelectedNode = Assert.Single(other.Children);
        main.NewTableCommand.Execute(null);
        var design = Assert.IsType<TableDesignTabViewModel>(main.SelectedTab);
        await design.ReloadCommand.ExecutionTask!;
        main.SelectedNode = root.Children.Single(n => n.Title == "app");
        design.TableName = "test";
        design.AddColumnCommand.Execute(null);
        design.Columns[0].Name = "value";
        design.ReviewCommand.Execute(null);
        await design.ApplyCommand.ExecuteAsync(null);
        Assert.Equal("postgres", Assert.Single(_provider.Applied).Baseline.Target.Database);
        Assert.Equal("app", main.SelectedNode.Title);
    }

    [Fact]
    public async Task Read_only_can_inspect_but_never_apply()
    {
        var manager = Manager(true);
        var main = await BrowserAsync(manager);
        Assert.False(main.CanNewTable);
        main.SelectedNode = Assert.Single(main.SelectedNode!.Children);
        main.OpenDesignCommand.Execute(null);
        var tab = Assert.IsType<TableDesignTabViewModel>(main.SelectedTab);
        await tab.ReloadCommand.ExecutionTask!;
        Assert.Equal(2, tab.Columns.Count);
        Assert.False(tab.CanEdit);
        Assert.False(tab.AddColumnCommand.CanExecute(null));
        var designer = new TableDesigner(manager, tab.Profile);
        var schema = await designer.ReadAsync("shop", null);
        var plan = designer.Plan(schema, new("test", [new(null, "x", "text")]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => designer.ApplyAsync(plan));
        Assert.Empty(_provider.Applied);
    }

    [Fact]
    public async Task Edited_profile_blocks_an_existing_draft()
    {
        var manager = Manager();
        var tab = new TableDesignTabViewModel("shop", "orders", _profile, manager);
        await tab.ReloadCommand.ExecuteAsync(null);
        tab.Columns[1].Name = "buyer";
        tab.ReviewCommand.Execute(null);
        manager.Save(_profile with { ReadOnly = true });
        await tab.ApplyCommand.ExecuteAsync(null);
        Assert.Contains("saved connection changed", tab.StatusText);
        Assert.True(tab.HasUnsavedChanges);
        Assert.Empty(_provider.Applied);
    }

    [Fact]
    public async Task Unknown_commit_and_stale_table_disable_replay()
    {
        foreach (var failure in new Exception[] { new SaveOutcomeUnknownException(new IOException()), new StructureConflictException() })
        {
            _provider.Failure = failure;
            var tab = new TableDesignTabViewModel("shop", "orders", _profile, Manager());
            await tab.ReloadCommand.ExecuteAsync(null);
            tab.Columns[1].Name = "buyer";
            tab.ReviewCommand.Execute(null);
            await tab.ApplyCommand.ExecuteAsync(null);
            Assert.True(tab.HasUnsavedChanges);
            Assert.False(tab.ApplyCommand.CanExecute(null));
            Assert.False(tab.CanEdit);
        }
    }

    [Fact]
    public async Task Protects_in_flight_commit_and_prevents_replay_after_reload_failure()
    {
        var main = await BrowserAsync(Manager());
        main.NewTableCommand.Execute(null);
        var tab = Assert.IsType<TableDesignTabViewModel>(main.SelectedTab);
        await tab.ReloadCommand.ExecutionTask!;
        tab.TableName = "items";
        tab.AddColumnCommand.Execute(null);
        tab.Columns[0].Name = "label";
        tab.ReviewCommand.Execute(null);
        var gate = new TaskCompletionSource();
        _provider.Gate = gate.Task;
        _provider.FailReload = true;
        var applying = tab.ApplyCommand.ExecuteAsync(null);
        Assert.False(await tab.ConfirmCloseAsync());
        Assert.False(await main.ConfirmExitAsync());
        Assert.False(tab.ApplyCommand.CanExecute(null));
        gate.SetResult();
        await applying;
        Assert.False(tab.HasUnsavedChanges);
        Assert.False(tab.CanEdit);
        Assert.Contains("refresh failed", tab.StatusText);
        Assert.Single(_provider.Applied);
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public async Task Designer_renders_and_review_never_executes(string theme)
    {
        await avalonia.Session.Dispatch(async () =>
        {
            Application.Current!.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
            var main = await BrowserAsync(Manager());
            var window = new MainWindow { DataContext = main };
            window.Show();
            try
            {
                main.Connections[0].IsExpanded = true;
                main.SelectedNode!.IsExpanded = true;
                main.NewTableCommand.Execute(null);
                var tab = Assert.IsType<TableDesignTabViewModel>(main.SelectedTab);
                await tab.ReloadCommand.ExecutionTask!;
                tab.TableName = "products";
                foreach (var (name, type) in new[] { ("id", "bigint"), ("sku", "text"), ("price", "numeric") })
                {
                    tab.AddColumnCommand.Execute(null);
                    tab.Columns[^1].Name = name;
                    tab.Columns[^1].Type = type;
                }
                tab.Columns[0].PrimaryKey = true;
                tab.Columns[0].Identity = true;
                tab.Columns[1].Unique = true;
                tab.Columns[2].DefaultOption = DesignColumnViewModel.LiteralDefault;
                tab.Columns[2].DefaultLiteral = "0";
                Dispatcher.UIThread.RunJobs();
                var view = Assert.Single(window.GetVisualDescendants().OfType<TableDesignTabView>());
                var input = view.GetVisualDescendants().OfType<TextBox>().Single(t => t.Text == "sku");
                input.Text = "product_code";
                tab.PrimaryCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                Assert.Contains("product_code", tab.Preview);
                Assert.Empty(_provider.Applied);
                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                var folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "screenshots"));
                frame.Save(Path.Combine(folder.FullName, $"designer-{theme}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                main.Confirm = _ => Task.FromResult(true);
                await tab.ReloadCommand.ExecuteAsync(null);
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }
}
