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

namespace BeharDB.App.Tests;

/// <summary>Editing and applying the design of a table that exists.</summary>
public partial class TableDesignTests
{
    private static async Task<TableDesignTabViewModel> OpenOrdersAsync(MainViewModel main)
    {
        main.SelectedNode = main.SelectedNode is ObjectNodeViewModel { Node.Kind: DbObjectKind.Schema } schema
            ? Assert.Single(schema.Children) : main.SelectedNode;
        main.OpenDesignCommand.Execute(null);
        var tab = Assert.IsType<TableDesignTabViewModel>(main.SelectedTab);
        await tab.ReloadCommand.ExecutionTask!;
        return tab;
    }

    private async Task<TableDesignTabViewModel> OrdersAsync()
    {
        var tab = new TableDesignTabViewModel("shop", "orders", _profile, Manager());
        await tab.ReloadCommand.ExecuteAsync(null);
        return tab;
    }

    [Fact]
    public async Task Undo_takes_back_one_change_at_a_time_and_a_run_of_typing_at_once()
    {
        var tab = await OrdersAsync();
        Assert.False(tab.UndoCommand.CanExecute(null));
        foreach (string typed in new[] { "b", "bu", "buyer" }) tab.Columns[1].Name = typed;
        tab.Columns[1].Nullable = false;
        tab.AddColumnCommand.Execute(null);
        tab.Columns[2].Name = "note";
        Assert.Equal("~", tab.Columns[1].Marker);

        tab.UndoCommand.Execute(null);
        Assert.Equal("", tab.Columns[2].Name);
        tab.UndoCommand.Execute(null);
        Assert.Equal(2, tab.Columns.Count);
        tab.UndoCommand.Execute(null);
        Assert.True(tab.Columns[1].Nullable);
        Assert.Equal("buyer", tab.Columns[1].Name);
        tab.UndoCommand.Execute(null);
        Assert.Equal("customer", tab.Columns[1].Name);
        Assert.False(tab.HasUnsavedChanges);
        Assert.False(tab.UndoCommand.CanExecute(null));

        for (int i = 0; i < 4; ++i) tab.RedoCommand.Execute(null);
        Assert.Equal(["id", "buyer", "note"], tab.Columns.Select(c => c.Name));
        Assert.True(tab.HasUnsavedChanges);
        tab.UndoCommand.Execute(null);
        tab.Columns[2].Name = "other";
        Assert.False(tab.RedoCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_check_box_that_changes_other_fields_is_one_change()
    {
        var tab = await OrdersAsync();
        tab.AddColumnCommand.Execute(null);
        var column = tab.Columns[2];
        column.Name = "number";
        column.Type = "bigint";
        column.DefaultOption = "now()";
        column.Identity = true;
        Assert.False(column.Nullable);
        Assert.Equal(DesignColumnViewModel.NoDefault, column.DefaultOption);
        while (tab.Columns.Count > 2 && tab.Columns[2].Identity) tab.UndoCommand.Execute(null);
        Assert.Equal("now()", tab.Columns[2].DefaultOption);
        Assert.True(tab.Columns[2].Nullable);
    }

    [Fact]
    public async Task Changes_a_column_and_shows_what_it_was()
    {
        var tab = await OrdersAsync();
        var column = tab.Columns[1];
        Assert.False(column.CanCast);
        column.Type = "varchar(20)";
        Assert.True(column.CanCast);
        column.ExplicitCast = true;
        column.DefaultOption = DesignColumnViewModel.LiteralDefault;
        column.DefaultLiteral = "nobody";
        column.Comment = "Who";
        Assert.Contains("Was text", column.Details);
        tab.ReviewCommand.Execute(null);
        Assert.Contains("TYPE varchar(20) USING \"customer\"::varchar(20)", tab.Preview);
        Assert.Contains("SET DEFAULT 'nobody'", tab.Preview);
        Assert.Contains("IS 'Who'", tab.Preview);
        Assert.NotEmpty(tab.Warnings);

        // What leaves the screen must not clear the design.
        column.Type = null!;
        column.DefaultOption = null!;
        tab.SchemaName = null!;
        Assert.Equal("varchar(20)", column.Type);
        Assert.Equal("shop", tab.SchemaName);
        Assert.NotEmpty(tab.Preview);
    }

    [Fact]
    public async Task Losing_values_has_to_be_accepted_in_each_review()
    {
        var tab = await OrdersAsync();
        tab.Columns[1].RemoveCommand.Execute(null);
        Assert.Equal("−", tab.Columns[1].Marker);
        Assert.False(tab.Columns[1].CanRename);
        tab.ReviewCommand.Execute(null);
        Assert.True(tab.NeedsAcknowledgement);
        Assert.False(tab.ApplyCommand.CanExecute(null));
        Assert.True(tab.ExportCommand.CanExecute(null));
        tab.Acknowledged = true;
        Assert.True(tab.ApplyCommand.CanExecute(null));
        tab.BackCommand.Execute(null);
        tab.ReviewCommand.Execute(null);
        Assert.False(tab.Acknowledged);
        Assert.False(tab.ApplyCommand.CanExecute(null));
        tab.Acknowledged = true;
        await tab.ApplyCommand.ExecuteAsync(null);
        Assert.Single(_provider.Applied);

        // The coordinator does not rely on the button.
        var designer = new TableDesigner(Manager(), _profile);
        var table = await designer.ReadAsync("shop", "orders");
        var plan = designer.Plan(table, table.ToDraft() with { Drop = true });
        await Assert.ThrowsAsync<InvalidOperationException>(() => designer.ApplyAsync(plan));
        await Assert.ThrowsAsync<InvalidOperationException>(() => designer.ApplyAsync(plan, new PlanApproval(true, "orders")));
        Assert.Single(_provider.Applied);
    }

    [Fact]
    public async Task Adds_keys_and_checks_with_names_that_follow_their_columns()
    {
        var tab = await OrdersAsync();
        tab.AddColumnCommand.Execute(null);
        tab.Columns[2].Name = "region";
        tab.AddConstraintCommand.Execute(ConstraintKind.ForeignKey);
        var key = tab.Constraints[1];
        key.Target = key.Keys.Single(k => k.Target.Table == "areas");
        Assert.Equal(2, key.Parts.Count);
        Assert.Contains("region", key.Parts[0].Pair);
        key.Parts[0].Column = tab.Columns[2];
        key.Parts[1].Column = tab.Columns[1];
        Assert.Equal("orders_region_customer_fkey", key.Name);
        key.OnDelete = DesignConstraintViewModel.Actions.Single(a => a.Value == ReferentialAction.Cascade);
        key.Validated = false;

        tab.AddConstraintCommand.Execute(ConstraintKind.Check);
        var check = tab.Constraints[2];
        check.Parts[0].Column = tab.Columns[1];
        check.Parts[0].Operator = DesignConstraintPart.Operators.Single(o => o.Value == CheckOperator.In);
        check.Parts[0].Values = "new\r\npaid\n";
        check.Name = "states";
        check.Parts[0].Values = "new\npaid, late";
        Assert.Equal("states", check.Name);
        tab.ReviewCommand.Execute(null);
        Assert.Contains("CONSTRAINT \"states\" CHECK (\"customer\" IN ('new', 'paid, late'))", tab.Preview);
        Assert.Contains("FOREIGN KEY (\"region\", \"customer\") REFERENCES \"shop\".\"areas\" (\"region\", \"code\") ON DELETE CASCADE NOT VALID", tab.Preview);

        // Undo and redo go through a draft and back.
        string sql = tab.Preview;
        tab.UndoCommand.Execute(null);
        tab.RedoCommand.Execute(null);
        tab.ReviewCommand.Execute(null);
        Assert.Equal(sql, tab.Preview);

        // A key cannot keep a column that is no longer in the design.
        tab.Columns[2].RemoveCommand.Execute(null);
        Assert.Null(tab.Constraints[1].Parts[0].Column);
        tab.ReviewCommand.Execute(null);
        Assert.Empty(tab.Preview);
        Assert.Contains("missing", tab.StatusText);
    }

    [Fact]
    public async Task Suggested_names_are_free_and_new_columns_can_be_reordered()
    {
        var tab = await OrdersAsync();
        tab.Constraints[0].RemoveCommand.Execute(null);
        tab.AddConstraintCommand.Execute(ConstraintKind.PrimaryKey);
        Assert.Equal("orders_pkey", tab.Constraints[1].Name); // the old one goes first
        tab.AddConstraintCommand.Execute(ConstraintKind.Unique);
        tab.AddConstraintCommand.Execute(ConstraintKind.Unique);
        foreach (var unique in tab.Constraints.Skip(2)) unique.Parts[0].Column = tab.Columns[1];
        Assert.Equal(["orders_customer_key", "orders_customer_key1"], tab.Constraints.Skip(2).Select(c => c.Name));
        foreach (string name in new[] { "a", "b" })
        {
            tab.AddColumnCommand.Execute(null);
            tab.Columns[^1].Name = name;
        }
        tab.Columns[3].MoveUpCommand.Execute(null);
        Assert.Equal(["id", "customer", "b", "a"], tab.Columns.Select(c => c.Name));
        tab.Columns[2].MoveUpCommand.Execute(null);
        Assert.Equal("b", tab.Columns[2].Name);
    }

    [Fact]
    public async Task Dropping_from_the_tree_asks_for_the_name_then_closes_the_design_and_marks_open_rows()
    {
        var manager = Manager();
        ItemsTable.AddTo(_provider.Fake);
        _provider.Fake.Tree["shop"] = [ItemsTable.Node];
        var main = await BrowserAsync(manager);
        var schema = main.SelectedNode;
        main.SelectedNode = Assert.Single(schema!.Children);
        main.OpenTableDataCommand.Execute(null);
        var rows = Assert.IsType<TableDataTabViewModel>(main.SelectedTab);
        await rows.RefreshCommand.ExecutionTask!;

        Assert.True(main.CanDropTable);
        await main.DropTableCommand.ExecuteAsync(null);
        var tab = Assert.IsType<TableDesignTabViewModel>(main.SelectedTab);
        Assert.True(tab.IsDropping);
        Assert.False(tab.HasUnsavedChanges);
        Assert.StartsWith("DROP TABLE", tab.Preview);
        tab.Acknowledged = true;
        tab.TypedName = ItemsTable.Node.Name;
        Assert.False(tab.ApplyCommand.CanExecute(null));
        tab.TypedName = tab.RequiredName!;
        Assert.True(tab.ApplyCommand.CanExecute(null));
        Assert.Empty(_provider.Applied);

        _provider.Fake.Tree["shop"] = [];
        await tab.ApplyCommand.ExecuteAsync(null);
        Assert.True(Assert.Single(_provider.Applied).Draft.Drop);
        Assert.Same(rows, Assert.Single(main.Tabs));
        Assert.Contains("dropped", rows.StatusText);
        Assert.Same(schema, main.SelectedNode);
        Assert.DoesNotContain(schema.Children, n => n.Title == ItemsTable.Node.Name);
    }

    [Fact]
    public async Task Going_back_from_a_drop_keeps_the_draft()
    {
        var tab = await OrdersAsync();
        tab.Columns[1].Name = "buyer";
        tab.DropCommand.Execute(null);
        Assert.DoesNotContain("buyer", tab.Preview);
        tab.BackCommand.Execute(null);
        Assert.False(tab.IsDropping);
        Assert.True(tab.HasUnsavedChanges);
        tab.ReviewCommand.Execute(null);
        Assert.Contains("buyer", tab.Preview);
        Assert.Equal("Apply changes", tab.ApplyText);
    }

    [Fact]
    public async Task A_renamed_and_moved_table_is_followed_by_its_design_and_the_tree()
    {
        var manager = Manager();
        _provider.Fake.Tree[""] = [new(DbObjectKind.Schema, "archive", HasChildren: true), new(DbObjectKind.Schema, "shop", HasChildren: true)];
        _provider.Fake.Tree["archive"] = [];
        var main = new MainViewModel(manager);
        var connection = Assert.Single(main.Connections);
        await connection.EnsureLoadedAsync();
        foreach (var node in connection.Children) await node.EnsureLoadedAsync();
        main.SelectedNode = Assert.Single(connection.Children[1].Children);
        var tab = await OpenOrdersAsync(main);
        tab.TableName = "past";
        tab.SchemaName = "archive";
        tab.OwnerName = "clerk";
        tab.ReviewCommand.Execute(null);
        Assert.Contains("OWNER TO \"clerk\"", tab.Preview);
        tab.Acknowledged = true;
        _provider.Fake.Tree["shop"] = [];
        _provider.Fake.Tree["archive"] = [new(DbObjectKind.Table, "past", "archive")];
        await tab.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(("archive", "past", "Design · past"), (tab.Schema, tab.Table, tab.Title));
        Assert.Equal("Changes applied.", tab.StatusText);
        Assert.False(tab.HasUnsavedChanges);
        Assert.DoesNotContain(connection.Children[1].Children, n => n.Title == "orders");
        Assert.Equal("past", Assert.Single(connection.Children[0].Children).Title);
    }

    [Fact]
    public async Task A_conflict_shows_what_changed_and_keeps_the_SQL()
    {
        var tab = await OrdersAsync();
        tab.Columns[1].Name = "buyer";
        tab.ReviewCommand.Execute(null);
        string? opened = null;
        _provider.Failure = new StructureConflictException();
        _provider.ChangedElsewhere = t => t with { Columns = t.Columns.SetItem(1, t.Columns[1] with { Type = "integer" }) };
        await tab.ApplyCommand.ExecuteAsync(null);
        Assert.Contains("text, nullable → integer, nullable", Assert.Single(tab.Differences));
        Assert.False(tab.ApplyCommand.CanExecute(null));
        Assert.False(tab.BackCommand.CanExecute(null));
        Assert.True(tab.ExportCommand.CanExecute(null));
        Assert.True(tab.HasUnsavedChanges);
        Assert.Null(opened);
        tab.Confirm = _ => Task.FromResult(true);
        await tab.ReloadCommand.ExecuteAsync(null);
        Assert.Equal("integer", tab.Columns[1].Type);
        Assert.True(tab.CanEdit);
    }

    [Fact]
    public async Task A_busy_table_keeps_the_draft_and_needs_a_new_review()
    {
        var tab = await OrdersAsync();
        tab.Columns[1].Name = "buyer";
        tab.ReviewCommand.Execute(null);
        _provider.Failure = new StructureLockedException("Rename", new IOException());
        await tab.ApplyCommand.ExecuteAsync(null);
        Assert.Contains("another session", tab.StatusText);
        Assert.False(tab.IsReviewing);
        Assert.True(tab.CanEdit);
        Assert.Equal("buyer", tab.Columns[1].Name);
        _provider.Failure = null;
        tab.ReviewCommand.Execute(null);
        await tab.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(2, _provider.Applied.Count);
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public async Task The_sections_render_and_leaving_them_changes_nothing(string theme)
    {
        await avalonia.Session.Dispatch(async () =>
        {
            Application.Current!.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
            var main = await BrowserAsync(Manager());
            var window = new MainWindow { DataContext = main };
            window.Show();
            var folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "screenshots"));
            void Capture(string name)
            {
                Dispatcher.UIThread.RunJobs();
                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                frame.Save(Path.Combine(folder.FullName, $"designer-{name}-{theme}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }

            try
            {
                var tab = await OpenOrdersAsync(main);
                tab.Columns[1].Type = "varchar(20)";
                tab.Columns[1].ShowsMore = true;
                tab.Columns[1].DefaultOption = DesignColumnViewModel.LiteralDefault;
                tab.Columns[1].DefaultLiteral = "nobody";
                tab.AddColumnCommand.Execute(null);
                tab.Columns[2].Name = "area";
                tab.Columns[2].DefaultOption = "now()";
                tab.AddConstraintCommand.Execute(ConstraintKind.ForeignKey);
                var key = tab.Constraints[1];
                key.Target = key.Keys.Single(k => k.Target.Table == "areas");
                key.Parts[0].Column = tab.Columns[2];
                key.Parts[1].Column = tab.Columns[1];
                tab.AddConstraintCommand.Execute(ConstraintKind.Check);
                tab.Constraints[2].Parts[0].Column = tab.Columns[1];
                tab.Constraints[2].Parts[0].Values = "x";
                tab.OwnerName = "clerk";
                tab.ReviewCommand.Execute(null);
                string sql = tab.Preview;
                Assert.NotEmpty(sql);
                Capture("review");
                tab.BackCommand.Execute(null);

                Dispatcher.UIThread.RunJobs();
                var view = Assert.Single(window.GetVisualDescendants().OfType<TableDesignTabView>());
                var sections = view.GetVisualDescendants().OfType<TabControl>().Single(t => t.Name == "Sections");
                foreach (var (index, name) in new[] { (0, "columns"), (1, "constraints"), (2, "table"), (3, "dependencies"), (1, "constraints"), (0, "columns") })
                {
                    sections.SelectedIndex = index;
                    Capture(name);
                }
                // Another tab of the window, and back: the fields are made anew.
                main.NewQueryCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                main.SelectedTab = tab;
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                Capture("small");
                tab.ReviewCommand.Execute(null);
                Assert.Equal(sql, tab.Preview);

                tab.DropCommand.Execute(null);
                Capture("drop");
                Assert.Empty(_provider.Applied);

                // Undo rebuilds the rows under the controls that show them.
                tab.BackCommand.Execute(null);
                while (tab.UndoCommand.CanExecute(null))
                {
                    tab.UndoCommand.Execute(null);
                    Dispatcher.UIThread.RunJobs();
                }
                Assert.False(tab.HasUnsavedChanges);
                while (tab.RedoCommand.CanExecute(null))
                {
                    tab.RedoCommand.Execute(null);
                    Dispatcher.UIThread.RunJobs();
                }
                tab.ReviewCommand.Execute(null);
                Assert.Equal(sql, tab.Preview);
                main.Confirm = _ => Task.FromResult(true);
                await tab.ReloadCommand.ExecuteAsync(null);
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }
}
