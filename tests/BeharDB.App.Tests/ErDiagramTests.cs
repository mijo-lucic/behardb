using Avalonia;
using BeharDB.App.Services;
using BeharDB.App.ViewModels;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using BeharDB.Providers.ContractTests;

namespace BeharDB.App.Tests;

/// <summary>The ER diagram of a schema: where its tables go, and the tab that shows them.</summary>
public class ErDiagramTests
{
    private readonly FakeDatabaseProvider _provider = new() { Capabilities = ProviderCapabilities.Schemas | ProviderCapabilities.Diagrams };
    private readonly ConnectionManager _manager;

    public ErDiagramTests()
    {
        _provider.Tree[""] = [new DbObjectNode(DbObjectKind.Schema, "shop", HasChildren: true)];
        _provider.Tree["shop"] = [new DbObjectNode(DbObjectKind.Table, "orders", "shop")];
        _provider.Diagrams["shop"] = Shop;
        _manager = new ConnectionManager(new ProviderRegistry([_provider]), new InMemoryProfileStore(), new InMemorySecretStore());
        _manager.Save(new ConnectionProfile { Name = "Shop", ProviderId = "fake" });
    }

    /// <summary>Orders refer to customers and to people of another schema, lines to orders and products.</summary>
    public static SchemaDiagram Shop { get; } = new("shop",
        [
            new DiagramTable("customers", [new("id", "integer", false, true), new("name", "text", false, false), new("email", "text", true, false)]),
            new DiagramTable("order_lines", [new("order_id", "bigint", false, true), new("line", "integer", false, true),
                new("product_id", "integer", false, false), new("amount", "numeric(12,2)", false, false)]),
            new DiagramTable("orders", [new("id", "bigint", false, true), new("customer_id", "integer", false, false),
                new("placed_by", "integer", true, false), new("placed_at", "timestamp with time zone", false, false)]),
            new DiagramTable("products", [new("id", "integer", false, true), new("title", "character varying(200)", false, false),
                new("parent_id", "integer", true, false)]),
            new DiagramTable("settings", [new("key", "text", false, true), new("value", "jsonb", true, false)]),
        ],
        [
            new DiagramReference("order_lines_order", "order_lines", ["order_id"], "shop", "orders", ["id"]),
            new DiagramReference("order_lines_product", "order_lines", ["product_id"], "shop", "products", ["id"]),
            new DiagramReference("orders_customer", "orders", ["customer_id"], "shop", "customers", ["id"]),
            new DiagramReference("orders_placed_by", "orders", ["placed_by"], "people", "staff", ["id"]),
            new DiagramReference("products_parent", "products", ["parent_id"], "shop", "products", ["id"]),
        ]);

    private async Task<(MainViewModel Main, TreeNodeViewModel Schema)> BrowseAsync()
    {
        var main = new MainViewModel(_manager);
        var connection = (ConnectionNodeViewModel)main.Connections[0];
        connection.IsExpanded = true;
        await connection.EnsureLoadedAsync();
        return (main, connection.Children[0]);
    }

    // ---- layout ----

    private static IReadOnlyDictionary<string, Point> Arrange(string[] tables, params (string From, string To)[] references) =>
        DiagramLayout.Arrange([.. tables.Select(t => (t, new Size(160, 100)))], references);

    [Fact]
    public void A_table_stands_left_of_the_tables_that_refer_to_it()
    {
        var at = Arrange(["lines", "orders", "customers", "products"],
            ("lines", "orders"), ("lines", "products"), ("orders", "customers"));

        Assert.True(at["customers"].X < at["orders"].X);
        Assert.True(at["orders"].X < at["lines"].X);
        Assert.True(at["products"].X < at["lines"].X);
    }

    [Fact]
    public void Tables_without_references_go_below_and_nothing_overlaps()
    {
        string[] lookups = [.. Enumerable.Range(1, 12).Select(i => $"lookup{i}")];
        var at = Arrange(["a", "b", .. lookups], ("a", "b"));

        double linkedBottom = Math.Max(at["a"].Y, at["b"].Y) + 100;
        Assert.All(lookups, l => Assert.True(at[l].Y >= linkedBottom, l));
        var boxes = at.Values.Select(p => new Rect(p, new Size(160, 100))).ToList();
        for (int i = 0; i < boxes.Count; i++)
            for (int j = i + 1; j < boxes.Count; j++)
                Assert.False(boxes[i].Intersects(boxes[j]), $"{boxes[i]} and {boxes[j]}");
    }

    [Fact]
    public void A_cycle_of_references_and_a_table_that_refers_to_itself_still_get_places()
    {
        var at = Arrange(["a", "b", "c", "tree"], ("a", "b"), ("b", "c"), ("c", "a"), ("tree", "tree"));

        Assert.Equal(4, at.Count);
        Assert.Equal(3, at.Where(p => p.Key != "tree").Select(p => p.Value.X).Distinct().Count());
    }

    // ---- the tab ----

    [Fact]
    public async Task A_schema_offers_its_diagram_only_where_the_database_can_draw_one()
    {
        var (main, schema) = await BrowseAsync();
        Assert.False(main.CanOpenErDiagram);

        main.SelectedNode = schema;
        Assert.True(main.CanOpenErDiagram);

        await schema.EnsureLoadedAsync();
        main.SelectedNode = schema.Children[0];
        Assert.False(main.CanOpenErDiagram);

        _provider.Capabilities = ProviderCapabilities.Schemas;
        main.SelectedNode = schema;
        Assert.False(main.CanOpenErDiagram);
    }

    [Fact]
    public async Task The_diagram_reads_its_schema_then_lets_go_of_the_connection()
    {
        var (main, schema) = await BrowseAsync();
        main.SelectedNode = schema;
        int opened = _provider.OpenCount, closed = _provider.DisposeCount;

        main.OpenErDiagramCommand.Execute(null);

        var tab = Assert.IsType<ErDiagramTabViewModel>(main.SelectedTab);
        await tab.ReloadCommand.ExecutionTask!;
        Assert.Equal("ER shop", tab.Title);
        Assert.Same(Shop, tab.Diagram);
        Assert.Equal("5 tables, 5 foreign keys.", tab.StatusText);
        Assert.Equal(opened + 1, _provider.OpenCount);
        Assert.Equal(closed + 1, _provider.DisposeCount);

        // The same schema again selects its tab.
        main.SelectedTab = main.Tabs[0];
        main.OpenErDiagramCommand.Execute(null);
        Assert.Same(tab, main.SelectedTab);
        Assert.Single(main.Tabs.OfType<ErDiagramTabViewModel>());
    }

    [Fact]
    public async Task A_table_of_the_diagram_opens_its_rows_as_the_tree_does()
    {
        var (main, schema) = await BrowseAsync();
        main.SelectedNode = schema;
        main.OpenErDiagramCommand.Execute(null);
        var diagram = Assert.IsType<ErDiagramTabViewModel>(main.SelectedTab);
        await diagram.ReloadCommand.ExecutionTask!;

        diagram.Open("orders");

        var rows = Assert.IsType<TableDataTabViewModel>(main.SelectedTab);
        Assert.Equal(new DbObjectNode(DbObjectKind.Table, "orders", "shop"), rows.Table);
        diagram.Open("orders");
        Assert.Single(main.Tabs.OfType<TableDataTabViewModel>());
    }

    [Fact]
    public async Task An_empty_schema_and_a_failure_are_told_in_the_status()
    {
        var (main, schema) = await BrowseAsync();
        _provider.Diagrams.Clear();
        main.SelectedNode = schema;
        main.OpenErDiagramCommand.Execute(null);
        var tab = Assert.IsType<ErDiagramTabViewModel>(main.SelectedTab);
        await tab.ReloadCommand.ExecutionTask!;
        Assert.Equal("The schema shop has no tables.", tab.StatusText);

        _provider.FailWith = new InvalidOperationException("permission denied for schema shop");
        await tab.ReloadCommand.ExecuteAsync(null);
        Assert.Equal("permission denied for schema shop", tab.StatusText);
        Assert.NotNull(tab.Diagram);
        Assert.False(tab.IsRunning);
    }

    [Fact]
    public async Task Reading_can_be_stopped()
    {
        var (main, schema) = await BrowseAsync();
        var gate = new TaskCompletionSource();
        _provider.DiagramGate = gate.Task;
        main.SelectedNode = schema;
        main.OpenErDiagramCommand.Execute(null);
        var tab = Assert.IsType<ErDiagramTabViewModel>(main.SelectedTab);
        Assert.True(tab.IsRunning);

        tab.StopCommand.Execute(null);
        await tab.ReloadCommand.ExecutionTask!;

        Assert.Equal("Stopped.", tab.StatusText);
        Assert.Null(tab.Diagram);
        Assert.True(tab.ReloadCommand.CanExecute(null));
    }
}
