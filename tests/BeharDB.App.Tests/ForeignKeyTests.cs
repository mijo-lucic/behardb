using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BeharDB.App.ViewModels;
using BeharDB.App.Views;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using BeharDB.Providers.ContractTests;

namespace BeharDB.App.Tests;

/// <summary>Follows foreign keys with real keys and clicks in an offscreen main window.</summary>
[Collection(AvaloniaTestCollection.Name)]
public class ForeignKeyTests
{
    private const int Id = 0, Customer = 1, Region = 2, Parent = 3;

    private static readonly DbObjectNode Orders = new(DbObjectKind.Table, "orders", "shop");
    private static readonly DbObjectNode Customers = new(DbObjectKind.Table, "customers", "shop");
    private static readonly DbObjectNode Regions = new(DbObjectKind.Table, "regions", "geo");

    private readonly AvaloniaTestSession _avalonia;
    private readonly FakeDatabaseProvider _provider = new();
    private MainViewModel _main = null!;
    private MainWindow _window = null!;

    public ForeignKeyTests(AvaloniaTestSession avalonia)
    {
        _avalonia = avalonia;
        _provider.Tree[""] = [Orders, Customers];
        foreach (string table in new[] { "orders", "customers", "regions" })
        {
            _provider.PrimaryKeys[table] = ["id"];
        }
        _provider.Columns["orders"] = new[] { "id", "customer_id", "region_id", "parent_id" }
            .Select(name => new TableColumn(name, IsNullable: true, HasDefault: false, IsReadOnly: false)).ToList();
        _provider.ForeignKeys["orders"] =
        [
            new(["customer_id", "region_id"], Customers, ["id", "region"]),
            new(["region_id"], Regions, ["id"]),
            new(["parent_id"], Orders, ["id"]),
        ];
        _provider.Execute = (statement, _) => statement.Text.StartsWith("page shop.orders") ? OrdersPage() : FakeTable.Page(statement, 1);
    }

    private static IAsyncEnumerable<QueryEvent> OrdersPage() => new QueryEvent[]
    {
        new ResultSetStarted(
        [
            new("id", "integer", typeof(int)), new("customer_id", "text", typeof(string)),
            new("region_id", "integer", typeof(int)), new("parent_id", "integer", typeof(int)),
        ]),
        new RowBatch([[1, "c1", 7, null], [2, "c2", null, 1], [3, null, 8, 1]]),
        new StatementCompleted(0, TimeSpan.FromMilliseconds(3)),
    }.ToAsyncEnumerable();

    private async Task WithOrders(Func<Task> test, bool readOnly = false)
    {
        var manager = new ConnectionManager(new ProviderRegistry([_provider]), new InMemoryProfileStore(), new InMemorySecretStore());
        manager.Save(new ConnectionProfile { Name = "dev", ProviderId = "fake", ReadOnly = readOnly });
        await _avalonia.Session.Dispatch(async () =>
        {
            _main = new MainViewModel(manager);
            _window = new MainWindow { DataContext = _main };
            _main.Confirm = _ => Task.FromResult(true);
            _window.Show();
            await _main.Connections[0].EnsureLoadedAsync();
            _main.OpenTableDataCommand.Execute(_main.Connections[0].Children[0]);
            await Loaded();
            await test();
            foreach (var tab in _main.Tabs.OfType<TableDataTabViewModel>().Where(t => t.HasUnsavedChanges))
            {
                tab.DiscardCommand.Execute(null);
            }
            _window.Close();
            return true; // makes Dispatch wait for the async body, so its failures are reported
        }, CancellationToken.None);
    }

    private TableDataTabViewModel Tab => Assert.IsType<TableDataTabViewModel>(_main.SelectedTab);

    private async Task Loaded()
    {
        Dispatcher.UIThread.RunJobs();
        await (Tab.RefreshCommand.ExecutionTask ?? Task.CompletedTask);
        Dispatcher.UIThread.RunJobs();
    }

    private DataGrid Grid => _window.GetVisualDescendants().OfType<DataGrid>().Single();

    private TableCell Cell(int row, int column) => Grid.GetVisualDescendants().OfType<TableCell>()
        .Single(c => c.IsEffectivelyVisible && c.DataContext == Tab.Data!.Rows[row] && Grid.Columns.IndexOf(DataGridColumn.GetColumnContainingElement(c)!) == column);

    private Button? Arrow(int row, int column) => Cell(row, column).Children.OfType<Button>().SingleOrDefault(b => b.IsVisible);

    private async Task Click(Visual target, Point at)
    {
        var point = target.TranslatePoint(at, _window)!.Value;
        _window.MouseMove(point);
        _window.MouseDown(point, MouseButton.Left);
        _window.MouseUp(point, MouseButton.Left);
        await Loaded();
    }

    private Task ClickArrow(int row, int column) => Click(Arrow(row, column)!, new Point(8, 8));

    private async Task PressCtrlG()
    {
        _window.KeyPressQwerty(PhysicalKey.G, RawInputModifiers.Control);
        _window.KeyReleaseQwerty(PhysicalKey.G, RawInputModifiers.Control);
        await Loaded();
    }

    [Fact]
    public Task The_arrow_opens_the_table_filtered_to_the_row() => WithOrders(async () =>
    {
        var orders = Tab;

        await ClickArrow(1, Parent);

        Assert.Equal(2, _main.Tabs.Count);
        Assert.NotSame(orders, Tab);
        Assert.Equal(Orders, Tab.Table);
        Assert.Equal("id = '1'", Tab.FilterText);
        Assert.Equal("shop.orders where id = '1'", Tab.TitleTip);
        Assert.Equal("page shop.orders where id = '1' order [id] limit 501 offset 0", _provider.Executed[^1]);
        Assert.Equal((null, ""), (orders.TitleTip, orders.FilterText));
    });

    [Fact]
    public Task Going_back_shows_the_first_table_again_though_it_has_more_columns() => WithOrders(async () =>
    {
        var orders = Tab;
        await ClickArrow(0, Customer);
        Assert.Single(Grid.Columns);

        _main.SelectedTab = orders;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(4, Grid.Columns.Count);
        Assert.Equal("c2", Cell(1, Customer).Children.OfType<TextBlock>().Single().Text);
    });

    [Fact]
    public Task Only_values_that_refer_to_a_row_have_an_arrow() => WithOrders(() =>
    {
        Assert.Equal(
            ["customer_id 0", "region_id 0", "region_id 2", "parent_id 1", "parent_id 2"], // a NULL in a composite key refers to nothing
            from column in Enumerable.Range(0, 4)
            from row in Enumerable.Range(0, 3)
            where Arrow(row, column) is not null
            select $"{Tab.Data!.Columns[column].Name} {row}");
        Assert.Equal("Go to shop.orders", Assert.IsType<ActionTip>(ToolTip.GetTip(Arrow(1, Parent)!)).Title);
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_composite_key_filters_by_all_its_columns() => WithOrders(async () =>
    {
        await ClickArrow(0, Customer);

        Assert.Equal((Customers, "id = 'c1' and region = '7'"), (Tab.Table, Tab.FilterText));
    });

    [Fact]
    public Task A_column_with_several_keys_offers_a_choice() => WithOrders(async () =>
    {
        await ClickArrow(0, Region);
        Assert.Single(_main.Tabs);

        var items = _window.GetVisualDescendants().OfType<MenuItem>().Where(i => i.Header is TextBlock).ToList();
        Assert.Equal(
            ["geo.regions where id = '7'", "shop.customers where id = 'c1' and region = '7'"],
            items.Select(i => ((TextBlock)i.Header!).Text));
        await Click(items[0], new Point(20, 10));

        Assert.Equal((Regions, "id = '7'"), (Tab.Table, Tab.FilterText));
    });

    [Fact]
    public Task Ctrl_G_follows_the_current_cell_and_does_nothing_without_a_key() => WithOrders(async () =>
    {
        await Click(Cell(1, Id), new Point(5, 5));
        await PressCtrlG();
        Assert.Single(_main.Tabs);

        await Click(Cell(1, Parent), new Point(5, 5));
        await PressCtrlG();
        Assert.Equal("id = '1'", Tab.FilterText);
    });

    [Fact]
    public Task The_same_link_selects_its_tab_and_the_tree_still_opens_the_whole_table() => WithOrders(async () =>
    {
        var orders = Tab;
        await ClickArrow(0, Customer);
        var link = Tab;
        _main.SelectedTab = orders;
        Dispatcher.UIThread.RunJobs();

        await ClickArrow(0, Customer);
        Assert.Same(link, Tab);
        Assert.Equal(2, _main.Tabs.Count);

        _main.OpenTableDataCommand.Execute(_main.Connections[0].Children[1]);
        await Loaded();
        Assert.Equal(3, _main.Tabs.Count);
        Assert.Equal((Customers, "", null), (Tab.Table, Tab.FilterText, Tab.TitleTip));

        // Once its filter is cleared, a followed tab is the whole table like any other.
        await link.ClearFilterCommand.ExecuteAsync(null);
        Assert.False(link.ShowsLink);
    });

    [Fact]
    public Task A_read_only_connection_has_links_too() => WithOrders(async () =>
    {
        Assert.Null(Tab.Data!.Edits);

        await ClickArrow(2, Parent);

        Assert.Equal("id = '1'", Tab.FilterText);
        Assert.True(Tab.Profile.ReadOnly);
    }, readOnly: true);

    [Fact]
    public Task An_unsaved_value_is_followed_as_typed_and_stays_unsaved() => WithOrders(async () =>
    {
        var orders = Tab;
        await orders.ToggleEditModeCommand.ExecuteAsync(null);
        orders.Data!.Edits!.SetText(orders.Data.Rows[0], Parent, "3");
        Dispatcher.UIThread.RunJobs();

        await ClickArrow(0, Parent);

        Assert.Equal("id = '3'", Tab.FilterText);
        Assert.True(orders.HasUnsavedChanges);
    });

    [Fact]
    public Task Typed_sql_has_no_links_and_a_refresh_picks_up_new_keys() => WithOrders(async () =>
    {
        _provider.Execute = (_, _) => OrdersPage();
        Tab.TypingPause = TimeSpan.Zero;
        Tab.SqlText = "select something else";
        await Tab.LiveRun;
        Assert.Null(Tab.Data!.Links);
        await Tab.ResetSqlCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(Arrow(1, Parent));

        _provider.ForeignKeys.Clear();
        await Tab.RefreshCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(Arrow(1, Parent));
    });

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public Task Links_are_drawn_beside_the_values(string theme) => WithOrders(() =>
    {
        Application.Current!.RequestedThemeVariant = theme == "dark" ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
        Dispatcher.UIThread.RunJobs();
        var cell = Cell(0, Customer);
        var text = cell.Children.OfType<TextBlock>().Single();
        Assert.True(text.Bounds.Right <= Arrow(0, Customer)!.Bounds.Left);
        Assert.InRange(cell.FindAncestorOfType<DataGridRow>()!.Bounds.Height, 24, 25); // no taller than without

        string directory = Path.Combine(AppContext.BaseDirectory, "screenshots");
        Directory.CreateDirectory(directory);
        _window.CaptureRenderedFrame()!.Save(Path.Combine(directory, $"foreign-keys-{theme}.png"));
        Application.Current.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        return Task.CompletedTask;
    });
}
