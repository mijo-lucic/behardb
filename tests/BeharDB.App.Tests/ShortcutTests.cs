using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using AvaloniaEdit.CodeCompletion;
using BeharDB.Providers.PostgreSql;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using BeharDB.App.ViewModels;
using BeharDB.App.Views;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using BeharDB.Providers.ContractTests;

namespace BeharDB.App.Tests;

/// <summary>Presses real keys in an offscreen main window.</summary>
[Collection(AvaloniaTestCollection.Name)]
public class ShortcutTests
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;
    private const RawInputModifiers CtrlShift = RawInputModifiers.Control | RawInputModifiers.Shift;

    private static readonly RawInputModifiers Undo = SystemKeys.Undo;

    private readonly FakeDatabaseProvider _provider = new();
    private readonly ConnectionManager _manager;
    private MainViewModel _main = null!;
    private MainWindow _window = null!;

    private readonly AvaloniaTestSession _avalonia;

    public ShortcutTests(AvaloniaTestSession avalonia)
    {
        _avalonia = avalonia;
        _provider.Tree[""] = [new DbObjectNode(DbObjectKind.Schema, "public", HasChildren: true)];
        _manager = new ConnectionManager(new ProviderRegistry([_provider]), new InMemoryProfileStore(), new InMemorySecretStore());
        _manager.Save(new ConnectionProfile { Name = "dev", ProviderId = "fake" });
    }

    private async Task InWindow(Func<Task> test)
    {
        await _avalonia.Session.Dispatch(async () =>
        {
            _main = new MainViewModel(_manager);
            _window = new MainWindow { DataContext = _main };
            _window.Show();
            _main.SelectedNode = _main.Connections[0];
            Dispatcher.UIThread.RunJobs();
            await test();
            _window.Close();
            return true; // makes Dispatch wait for the async body, so its failures are reported
        }, CancellationToken.None);
    }

    private void Press(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        _window.KeyPressQwerty(key, modifiers);
        _window.KeyReleaseQwerty(key, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    private void FocusTree()
    {
        _window.GetVisualDescendants().OfType<TreeViewItem>().First().Focus();
        Dispatcher.UIThread.RunJobs();
    }

    private QueryTabViewModel QueryTab => Assert.IsType<QueryTabViewModel>(_main.SelectedTab);

    private TableDataTabViewModel TableTab => Assert.IsType<TableDataTabViewModel>(_main.SelectedTab);

    /// <summary>Expands the tree down to the table "orders" and returns its row.</summary>
    private async Task<TreeViewItem> ShowOrdersTable()
    {
        _provider.Tree["public"] = [new DbObjectNode(DbObjectKind.Table, "orders", "public")];
        _provider.PrimaryKeys["orders"] = ["id"];
        _provider.Execute = (statement, _) => FakeTable.Page(statement, 1200);
        TreeNodeViewModel node = _main.Connections[0];
        while (node.Title != "orders")
        {
            node.IsExpanded = true;
            await node.EnsureLoadedAsync();
            Dispatcher.UIThread.RunJobs();
            node = node.Children[0];
        }
        return Row("orders");
    }

    private TreeViewItem Row(string title) =>
        _window.GetVisualDescendants().OfType<TreeViewItem>().Single(i => i.DataContext is TreeNodeViewModel n && n.Title == title);

    private void DoubleClick(Point point)
    {
        for (int i = 0; i < 2; i++)
        {
            _window.MouseDown(point, MouseButton.Left);
            _window.MouseUp(point, MouseButton.Left);
        }
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>The title text of a tree row, in window coordinates.</summary>
    private Point TitleOf(TreeViewItem row)
    {
        var text = row.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == ((TreeNodeViewModel)row.DataContext!).Title);
        return text.TranslatePoint(new Point(4, text.Bounds.Height / 2), _window)!.Value;
    }

    private async Task LoadingDone()
    {
        await (TableTab.RefreshCommand.ExecutionTask ?? Task.CompletedTask);
        Dispatcher.UIThread.RunJobs();
    }

    private bool FocusIsInTheGrid =>
        (_window.FocusManager!.GetFocusedElement() as Visual)?.FindAncestorOfType<DataGrid>(includeSelf: true) is not null;

    private TextEditor Editor => _window.GetVisualDescendants().OfType<TextEditor>().Single();

    private async Task OpenCompletionEditor(string sql)
    {
        _provider.Dialect = new PostgreSqlDialect();
        _provider.Tree["public"] = [new(DbObjectKind.Table, "orders", "public")];
        _provider.CompletionColumns[("public", "orders")] = ["id", "customer_id"];
        await _main.Connections[0].EnsureLoadedAsync();
        Press(PhysicalKey.T, Ctrl);
        Editor.Text = sql.Replace("|", "");
        Editor.CaretOffset = sql.IndexOf('|');
    }

    private CompletionWindow? Suggestions => _window.OpenedPopups.OfType<CompletionWindow>().SingleOrDefault();

    private async Task<CompletionWindow> AwaitSuggestions()
    {
        for (int i = 0; i < 100 && Suggestions == null; i++) await Task.Delay(20);
        return Assert.IsType<CompletionWindow>(Suggestions);
    }

    [Fact]
    public Task Keywords_and_builtin_functions_work_before_connecting() => InWindow(async () =>
    {
        _provider.Dialect = new PostgreSqlDialect();
        Press(PhysicalKey.T, Ctrl);
        _window.KeyTextInput("S");
        _window.KeyTextInput("E");
        await AwaitSuggestions();
        Press(PhysicalKey.Tab);
        Assert.Equal("SELECT", Editor.Text);
        _window.KeyTextInput(" cou");
        Press(PhysicalKey.Space, Ctrl);
        await AwaitSuggestions();
        Press(PhysicalKey.Enter);
        Assert.Equal("SELECT count()", Editor.Text);
        Assert.Equal(Editor.Text.Length - 1, Editor.CaretOffset);
        Press(PhysicalKey.Z, Undo);
        Assert.Equal("SELECT cou", Editor.Text);
        Assert.Equal(0, _provider.OpenCount);
        Assert.Empty(_provider.Executed);
    });

    [Fact]
    public Task Function_overloads_have_one_entry_and_preserve_existing_arguments() => InWindow(async () =>
    {
        await OpenCompletionEditor("select public.calc|ulate (id) from orders");
        _provider.Functions.Add(new("calculate_total", "public", "calculate_total(integer) → numeric"));
        _provider.Functions.Add(new("calculate_total", "public", "calculate_total(text) → numeric"));
        Press(PhysicalKey.Space, Ctrl);
        var popup = await AwaitSuggestions();
        var item = Assert.Single(popup.CompletionList.CompletionData);
        Assert.Contains("calculate_total(text)", Assert.IsType<string>(item.Description));
        Press(PhysicalKey.Tab);
        Assert.Equal("select public.calculate_total (id) from orders", Editor.Text);
        Assert.Empty(_provider.Executed);
    });

    [Fact]
    public Task Cte_name_is_inserted_without_a_schema_or_trailing_dot() => InWindow(async () =>
    {
        await OpenCompletionEditor("with \"Order Summary\" as (select id from orders) select * from or|");
        Press(PhysicalKey.Space, Ctrl);
        var popup = await AwaitSuggestions();
        Assert.Equal("Order Summary", popup.CompletionList.SelectedItem.Text);
        Press(PhysicalKey.Tab);
        Assert.Equal("with \"Order Summary\" as (select id from orders) select * from \"Order Summary\"", Editor.Text);
        Assert.Null(Suggestions);
        Assert.Empty(_provider.Executed);
    });

    [Fact]
    public Task Dot_in_nested_query_completes_the_correlated_cte_alias() => InWindow(async () =>
    {
        await OpenCompletionEditor("with recent as (select id as \"Order ID\" from orders) select * from recent r where exists (select 1 from orders o where o.id = r|)");
        int reads = _provider.CatalogReads;
        _window.KeyTextInput(".");
        var popup = await AwaitSuggestions();
        Assert.Equal("Order ID", Assert.Single(popup.CompletionList.CompletionData).Text);
        Press(PhysicalKey.Enter);
        Assert.EndsWith("where o.id = r.\"Order ID\")", Editor.Text);
        Assert.Equal(reads, _provider.CatalogReads);
        Assert.Empty(_provider.Executed);
        Press(PhysicalKey.Z, Undo);
        Assert.EndsWith("where o.id = r.)", Editor.Text);
    });

    [Fact]
    public Task Completing_an_existing_schema_keeps_one_dot_and_the_table_name() => InWindow(async () =>
    {
        await OpenCompletionEditor("select * from pu|blic.orders");
        Press(PhysicalKey.Space, Ctrl);
        await AwaitSuggestions();
        Press(PhysicalKey.Tab);
        Assert.Equal("select * from \"public\".orders", Editor.Text);
        await AwaitSuggestions();
        Press(PhysicalKey.Escape);
    });

    [Fact]
    public Task Completion_failure_does_not_change_run_state_and_can_be_retried() => InWindow(async () =>
    {
        await OpenCompletionEditor("select * from public.|");
        var original = QueryTab.StatusText;
        _provider.BeforeCatalogRead = _ => throw new InvalidOperationException("denied");
        Press(PhysicalKey.Space, Ctrl);
        var hint = _window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "CompletionHint");
        for (int i = 0; i < 100 && string.IsNullOrEmpty(hint.Text); i++) await Task.Delay(20);
        Assert.Contains("retry", hint.Text);
        Assert.Empty(QueryTab.Messages);
        Assert.Equal(original, QueryTab.StatusText);
        _provider.BeforeCatalogRead = null;
        Press(PhysicalKey.Space, Ctrl);
        await AwaitSuggestions();
        Assert.True(string.IsNullOrEmpty(hint.Text));
        Press(PhysicalKey.Escape);
    });

    [Fact]
    public Task Typing_a_prefix_filters_and_replaces_the_entire_name() => InWindow(async () =>
    {
        await OpenCompletionEditor("select |st from orders");
        _window.KeyTextInput("c");
        _window.KeyTextInput("u");
        await AwaitSuggestions();
        _window.KeyTextInput("s");
        await AwaitSuggestions();
        Press(PhysicalKey.Enter);
        Assert.Equal("select \"customer_id\" from orders", Editor.Text);
    });

    [Fact]
    public Task Closing_a_tab_cancels_a_pending_completion_read() => InWindow(async () =>
    {
        await OpenCompletionEditor("select * from public.|");
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _provider.BeforeCatalogRead = async ct =>
        {
            started.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, ct); }
            finally { cancelled.TrySetResult(); }
        };
        Press(PhysicalKey.Space, Ctrl);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Press(PhysicalKey.W, Ctrl);
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Empty(_main.Tabs);
        Assert.Null(Suggestions);
        Assert.Equal(0, _provider.CancelCount);
    });

    [Fact]
    public Task Switching_tabs_discards_a_late_result() => InWindow(async () =>
    {
        await OpenCompletionEditor("select * from public.|");
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _provider.BeforeCatalogRead = t => { started.TrySetResult(); return release.Task.WaitAsync(t); };
        Press(PhysicalKey.Space, Ctrl);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Press(PhysicalKey.T, Ctrl);
        release.SetResult();
        await Task.Delay(100);
        Assert.Equal(2, _main.Tabs.Count);
        Assert.Empty(Editor.Text);
        Assert.Null(Suggestions);
    });

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public Task Large_completion_popup_renders_in_both_themes(string theme) => InWindow(async () =>
    {
        _window.RequestedThemeVariant = theme == "light" ? Avalonia.Styling.ThemeVariant.Light : Avalonia.Styling.ThemeVariant.Dark;
        await OpenCompletionEditor("select * from public.|");
        _provider.Tree["public"] = Enumerable.Range(0, 10_000)
            .Select(i => new DbObjectNode(DbObjectKind.Table, $"orders_{i:D5}", "public")).ToArray();
        var output = Path.Combine(AppContext.BaseDirectory, "screenshots");
        Directory.CreateDirectory(output);
        foreach (string pass in new[] { "cold", "warm" })
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            Press(PhysicalKey.Space, Ctrl);
            while (Suggestions == null && timer.Elapsed < TimeSpan.FromSeconds(3)) await Task.Delay(1);
            var popup = Assert.IsType<CompletionWindow>(Suggestions);
            Dispatcher.UIThread.RunJobs();
            timer.Stop();
            File.WriteAllText(Path.Combine(output, $"completion-{theme}-{pass}.txt"), timer.Elapsed.ToString());
            Assert.Equal(100, popup.CompletionList.CompletionData.Count);
            var child = popup.Child!;
            Assert.True(child.Bounds.Width > 100 && child.Bounds.Height > 100, child.Bounds.ToString());
            using var frame = new Avalonia.Media.Imaging.RenderTargetBitmap(PixelSize.FromSize(child.Bounds.Size, 1));
            frame.Render(child);
            frame.Save(Path.Combine(output, $"completion-{theme}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            Press(PhysicalKey.Escape);
        }
    });

    [Fact]
    public Task Complete_schema_then_table_without_running_and_undo_table_as_one_edit() => InWindow(async () =>
    {
        await OpenCompletionEditor("select * from pu|");
        Press(PhysicalKey.Space, Ctrl);
        await AwaitSuggestions();
        Press(PhysicalKey.Tab);
        Assert.Equal("select * from \"public\".", Editor.Text);
        await AwaitSuggestions();
        Press(PhysicalKey.Enter);
        Assert.Equal("select * from \"public\".\"orders\"", Editor.Text);
        Assert.Equal(Editor.Text, QueryTab.SqlText);
        Press(PhysicalKey.Z, Undo);
        Assert.Equal("select * from \"public\".", Editor.Text);
        Assert.Empty(_provider.Executed);
        Assert.Equal(1, _provider.OpenCount);
    });

    [Fact]
    public Task Dot_opens_alias_columns_and_arrows_select_the_next_item() => InWindow(async () =>
    {
        await OpenCompletionEditor("select o| from orders o");
        _window.KeyTextInput(".");
        var popup = await AwaitSuggestions();
        Assert.Equal(["customer_id", "id"], popup.CompletionList.CompletionData.Select(d => d.Text));
        Press(PhysicalKey.ArrowDown);
        Press(PhysicalKey.Tab);
        Assert.Equal("select o.\"id\" from orders o", Editor.Text);
    });

    [Theory]
    [InlineData(PhysicalKey.Enter, Ctrl)]
    [InlineData(PhysicalKey.F5, RawInputModifiers.None)]
    public Task Run_dismisses_completion_without_inserting(PhysicalKey key, RawInputModifiers modifiers) => InWindow(async () =>
    {
        await OpenCompletionEditor("select * from public.or|");
        Press(PhysicalKey.Space, Ctrl);
        await AwaitSuggestions();
        Press(key, modifiers);
        await QueryTab.RunCommand.ExecutionTask!;
        Assert.Equal(["select * from public.or"], _provider.Executed);
        Assert.Null(Suggestions);
    });

    [Fact]
    public Task Escape_dismisses_completion_before_cancelling_the_query() => InWindow(async () =>
    {
        var started = new TaskCompletionSource();
        _provider.Execute = (_, cancel) => Sleep(started, cancel);
        await OpenCompletionEditor("select * from public.or|");
        Press(PhysicalKey.F5);
        await started.Task;
        Press(PhysicalKey.Space, Ctrl);
        await AwaitSuggestions();
        Press(PhysicalKey.Escape);
        Assert.Null(Suggestions);
        Assert.Equal(0, _provider.CancelCount);
        Press(PhysicalKey.Escape);
        await QueryTab.RunCommand.ExecutionTask!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, _provider.CancelCount);
    });

    [Theory]
    [InlineData(PhysicalKey.T)]
    [InlineData(PhysicalKey.N)]
    public Task New_query_opens_one_tab_and_focuses_its_editor(PhysicalKey key) => InWindow(() =>
    {
        FocusTree();

        Press(key, Ctrl);

        Assert.Single(_main.Tabs);
        Assert.True(Editor.TextArea.IsFocused);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(PhysicalKey.F5, RawInputModifiers.None)]
    [InlineData(PhysicalKey.Enter, Ctrl)]
    public Task Run_works_from_the_editor_and_leaves_the_text_alone(PhysicalKey key, RawInputModifiers modifiers) => InWindow(async () =>
    {
        Press(PhysicalKey.T, Ctrl);
        Editor.Text = "select 1";

        Press(key, modifiers);
        await (QueryTab.RunCommand.ExecutionTask ?? Task.CompletedTask);

        Assert.Equal(["select 1"], _provider.Executed);
        Assert.Equal("select 1", Editor.Text);
    });

    [Fact]
    public Task F5_in_the_tree_refreshes_and_does_not_run_the_query() => InWindow(async () =>
    {
        Press(PhysicalKey.T, Ctrl);
        Editor.Text = "delete from t";
        FocusTree();

        Press(PhysicalKey.F5);
        await (_main.RefreshCommand.ExecutionTask ?? Task.CompletedTask);

        Assert.Empty(_provider.Executed);
        Assert.Equal("public", Assert.Single(_main.Connections[0].Children).Title);
    });

    [Fact]
    public Task Escape_cancels_from_the_tree_and_ctrl_enter_adds_no_line_while_running() => InWindow(async () =>
    {
        var started = new TaskCompletionSource();
        _provider.Execute = (_, cancel) => Sleep(started, cancel);
        Press(PhysicalKey.T, Ctrl);
        Editor.Text = "select pg_sleep(60)";
        Press(PhysicalKey.F5);
        var running = QueryTab.RunCommand.ExecutionTask!;
        await started.Task;

        Press(PhysicalKey.Enter, Ctrl);
        Assert.Equal("select pg_sleep(60)", Editor.Text);

        FocusTree();
        Press(PhysicalKey.Escape);
        await running.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.StartsWith("Cancelled after", QueryTab.StatusText);
    });

#pragma warning disable CS8425 // takes the fake's cancel token as a plain argument
    private static async IAsyncEnumerable<QueryEvent> Sleep(TaskCompletionSource started, CancellationToken cancel)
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
#pragma warning restore CS8425

    [Fact]
    public Task Double_click_on_a_table_shows_its_rows_once_and_F5_then_reloads_them() => InWindow(async () =>
    {
        var row = await ShowOrdersTable();

        DoubleClick(TitleOf(row));
        await LoadingDone();

        Assert.Equal("orders", Assert.Single(_main.Tabs).Title);
        Assert.Equal(500, TableTab.Data!.Rows.Count);
        var grid = _window.GetVisualDescendants().OfType<DataGrid>().Single();
        Assert.Equal("id", Assert.Single(grid.Columns).Header);
        Assert.True(FocusIsInTheGrid);

        Press(PhysicalKey.F5);
        await LoadingDone();
        Assert.Equal(2, _provider.Executed.Count);

        DoubleClick(TitleOf(row));
        await LoadingDone();
        Assert.Single(_main.Tabs);
        Assert.Equal(2, _provider.Executed.Count); // only selects the open tab
        Assert.True(FocusIsInTheGrid);
    });

    [Fact]
    public Task Double_click_beside_the_table_or_on_a_schema_opens_nothing() => InWindow(async () =>
    {
        var row = await ShowOrdersTable();
        _main.SelectedNode = (TreeNodeViewModel)row.DataContext!;
        var tree = _window.GetVisualDescendants().OfType<TreeView>().Single();

        DoubleClick(tree.TranslatePoint(new Point(40, tree.Bounds.Height - 20), _window)!.Value);
        Assert.Empty(_main.Tabs);

        var schema = (TreeNodeViewModel)Row("public").DataContext!;
        DoubleClick(TitleOf(Row("public")));
        Assert.Empty(_main.Tabs);
        Assert.False(schema.IsExpanded); // still collapses and expands
    });

    [Fact]
    public Task Enter_opens_a_table_and_still_expands_a_schema() => InWindow(async () =>
    {
        var row = await ShowOrdersTable();
        var schema = Row("public");
        var schemaNode = (TreeNodeViewModel)schema.DataContext!;
        _main.SelectedNode = schemaNode;
        schema.Focus();
        Press(PhysicalKey.Enter);
        Assert.Empty(_main.Tabs);
        Assert.False(schemaNode.IsExpanded);
        Press(PhysicalKey.Enter);
        Assert.True(schemaNode.IsExpanded);

        row = Row("orders");
        _main.SelectedNode = (TreeNodeViewModel)row.DataContext!;
        row.Focus();
        Press(PhysicalKey.Enter);
        await LoadingDone();

        Assert.Equal(500, TableTab.Data!.Rows.Count);
    });

    [Fact]
    public Task Query_and_table_tabs_each_show_their_own_view() => InWindow(async () =>
    {
        var row = await ShowOrdersTable();
        Press(PhysicalKey.T, Ctrl);
        Editor.Text = "select 1";
        DoubleClick(TitleOf(row));
        await LoadingDone();
        Assert.Empty(_window.GetVisualDescendants().OfType<TextEditor>());

        _main.SelectedTab = _main.Tabs[0];
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("select 1", Editor.Text);
        Assert.Empty(_window.GetVisualDescendants().OfType<TableDataTabView>());
    });

    [Fact]
    public Task Next_page_starts_at_its_first_row() => InWindow(async () =>
    {
        DoubleClick(TitleOf(await ShowOrdersTable()));
        await LoadingDone();
        var grid = _window.GetVisualDescendants().OfType<DataGrid>().Single();
        grid.ScrollIntoView(TableTab.Data!.Rows[^1], null);
        Dispatcher.UIThread.RunJobs();

        await TableTab.NextPageCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        var visible = grid.GetVisualDescendants().OfType<DataGridRow>().Where(r => r.IsVisible)
            .Select(r => (int)((ResultRow)r.DataContext!)[0]!);
        Assert.Equal(501, visible.Min());
    });

    private DataGridColumnHeader Header(string name) => _window.GetVisualDescendants().OfType<DataGridColumnHeader>()
        .Single(h => h.IsVisible && h.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == name));

    private double HeaderX(string name) => Header(name).TranslatePoint(default, _window)!.Value.X;

    private string HeaderText(string name) =>
        string.Join(" ", Header(name).GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text));

    private async Task ClickHeader(string name)
    {
        var header = Header(name);
        var point = header.TranslatePoint(new Point(20, header.Bounds.Height / 2), _window)!.Value;
        _window.MouseMove(point);
        _window.MouseDown(point, MouseButton.Left);
        _window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        if (_main.SelectedTab is TableDataTabViewModel table)
        {
            await (table.SortCommand.ExecutionTask ?? Task.CompletedTask);
        }
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public Task Clicking_a_column_header_sorts_on_the_server_and_marks_the_column() => InWindow(async () =>
    {
        var row = await ShowOrdersTable();
        var columns = Enumerable.Range(1, 30).Select(i => new ColumnInfo($"column_{i}", "integer", typeof(int))).ToList();
        _provider.Execute = (_, _) => new QueryEvent[]
        {
            new ResultSetStarted(columns),
            // Not in order of any kind: the grid must show rows exactly as the server sent them.
            new RowBatch(new[] { 2, 3, 1 }.Select(v => columns.Select(_ => (object?)v).ToArray()).ToList()),
            new StatementCompleted(0, TimeSpan.Zero),
        }.ToAsyncEnumerable();
        DoubleClick(TitleOf(row));
        await LoadingDone();
        var grid = _window.GetVisualDescendants().OfType<DataGrid>().Single();
        grid.ScrollIntoView(TableTab.Data!.Rows[0], grid.Columns[^1]);
        Dispatcher.UIThread.RunJobs();
        double before = HeaderX("column_29");

        await ClickHeader("column_29");

        Assert.Contains("order [column_29,id]", _provider.Executed[^1]);
        Assert.Equal("column_29 ▲", HeaderText("column_29"));
        Assert.Equal("column_29", grid.Columns[28].Header); // what is copied to the clipboard
        Assert.InRange(HeaderX("column_29"), before - 40, before + 40); // did not scroll away
        var shown = grid.GetVisualDescendants().OfType<DataGridRow>().Where(r => r.IsVisible).OrderBy(r => r.Bounds.Y);
        Assert.Equal([2, 3, 1], shown.Select(r => (int)((ResultRow)r.DataContext!)[0]!));

        await ClickHeader("column_29");
        Assert.Contains("order [column_29 desc,id]", _provider.Executed[^1]);
        Assert.Equal("column_29 ▼", HeaderText("column_29"));

        await ClickHeader("column_29");
        Assert.Contains("order [id]", _provider.Executed[^1]);
        Assert.Equal("column_29", HeaderText("column_29"));
    });

    [Fact]
    public Task Query_results_are_not_sorted_by_clicking_a_header() => InWindow(async () =>
    {
        await ShowOrdersTable();
        Press(PhysicalKey.T, Ctrl);
        Editor.Text = "select id from orders limit 5 offset 0";
        Press(PhysicalKey.F5);
        await (QueryTab.RunCommand.ExecutionTask ?? Task.CompletedTask);
        Dispatcher.UIThread.RunJobs();

        await ClickHeader("id");

        Assert.Single(_provider.Executed);
        Assert.Equal("id", HeaderText("id"));
    });

    private TextBox FilterBox => _window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "FilterBox");

    [Fact]
    public Task Typing_a_filter_and_pressing_Enter_applies_it_and_keeps_focus_in_the_box() => InWindow(async () =>
    {
        DoubleClick(TitleOf(await ShowOrdersTable()));
        await LoadingDone();
        FilterBox.Focus();

        _window.KeyTextInput("id > 5x");
        Press(PhysicalKey.Backspace);
        Assert.Single(_provider.Executed);
        Press(PhysicalKey.Enter);
        await (TableTab.ApplyFilterCommand.ExecutionTask ?? Task.CompletedTask);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("page public.orders where id > 5 order [id] limit 501 offset 0", _provider.Executed[^1]);
        Assert.Equal(2, _provider.Executed.Count);
        Assert.True(FilterBox.IsFocused);
        Assert.Single(_main.Tabs);
    });

    [Fact]
    public Task Each_table_tab_keeps_its_own_filter() => InWindow(async () =>
    {
        DoubleClick(TitleOf(await ShowOrdersTable()));
        await LoadingDone();
        var first = TableTab;
        FilterBox.Focus();
        _window.KeyTextInput("id > 5");
        var second = new TableDataTabViewModel(new DbObjectNode(DbObjectKind.View, "v", "public"), first.Profile, _manager);
        _main.Tabs.Add(second);

        _main.SelectedTab = second;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("", FilterBox.Text ?? "");

        _main.SelectedTab = first;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("id > 5", FilterBox.Text);
        Assert.Equal("", second.FilterText);
    });

    [Fact]
    public Task Ctrl_W_closes_the_current_tab() => InWindow(() =>
    {
        Press(PhysicalKey.T, Ctrl);

        Press(PhysicalKey.W, Ctrl);

        Assert.Empty(_main.Tabs);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Connection_shortcuts_open_the_dialog_for_new_and_edit() => InWindow(() =>
    {
        var titles = new List<string>();
        _main.ShowConnectionDialog = dialog =>
        {
            titles.Add(dialog.WindowTitle);
            return Task.FromResult<ConnectionProfile?>(null);
        };

        Press(PhysicalKey.N, CtrlShift);
        Press(PhysicalKey.F4);

        Assert.Equal(["New connection", "Edit connection"], titles);
        Assert.Empty(_main.Tabs);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Ctrl_T_in_the_connection_dialog_tests_the_connection() => InWindow(async () =>
    {
        var viewModel = new ConnectionDialogViewModel(_manager) { Name = "dev" };
        var dialog = new ConnectionDialog { DataContext = viewModel };
        dialog.Show();
        Dispatcher.UIThread.RunJobs();

        dialog.KeyPressQwerty(PhysicalKey.T, Ctrl);
        await (viewModel.TestCommand.ExecutionTask ?? Task.CompletedTask);

        Assert.Equal("Connected: Fake 1.0", viewModel.StatusText);
        dialog.Close();
    });

    [Fact]
    public Task F1_opens_keyboard_shortcuts_directly_and_escape_closes_it() => InWindow(() =>
    {
        Press(PhysicalKey.T, Ctrl); // from the editor, which must not swallow the key

        Press(PhysicalKey.F1);
        var help = Assert.IsType<HelpDialog>(Assert.Single(_window.OwnedWindows));
        help.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        Assert.Empty(_window.OwnedWindows);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData("Keyboard Shortcuts", typeof(HelpDialog))]
    [InlineData("About BeharDB", typeof(AboutDialog))]
    public Task Help_menu_opens_the_selected_dialog(string label, Type dialogType) => InWindow(() =>
    {
        var helpButton = _window.GetVisualDescendants().OfType<Button>()
            .Single(button => AutomationProperties.GetName(button) == "Help");
        Click(helpButton);

        var flyout = Assert.IsType<MenuFlyout>(helpButton.Flyout);
        Assert.True(flyout.IsOpen);
        Assert.Empty(_window.OwnedWindows);
        var items = flyout.Items.Cast<MenuItem>().ToArray();
        Assert.Equal(["Keyboard Shortcuts", "About BeharDB"], items.Select(item => item.Header));

        Click(items.Single(item => Equals(item.Header, label)));
        Assert.False(flyout.IsOpen);
        var dialog = Assert.Single(_window.OwnedWindows);
        Assert.IsType(dialogType, dialog);
        Assert.Equal(label, dialog.Title);

        dialog.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(_window.OwnedWindows);
        return Task.CompletedTask;

        static void Click(Control control)
        {
            var root = TopLevel.GetTopLevel(control)!;
            var center = new Point(control.Bounds.Width / 2, control.Bounds.Height / 2);
            var point = control.TranslatePoint(center, root)!.Value;
            root.MouseDown(point, MouseButton.Left);
            root.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public Task Disconnect_and_refresh_act_on_the_selected_connection() => InWindow(async () =>
    {
        var connection = (ConnectionNodeViewModel)_main.Connections[0];

        Press(PhysicalKey.R, Ctrl);
        await (_main.RefreshCommand.ExecutionTask ?? Task.CompletedTask);
        Assert.True(connection.IsConnected);

        Press(PhysicalKey.D, CtrlShift);
        await (_main.DisconnectCommand.ExecutionTask ?? Task.CompletedTask);
        Assert.False(connection.IsConnected);
    });

    /// <summary>Right-clicks a tree row and returns the items the menu shows.</summary>
    private Dictionary<string, MenuItem> RightClick(string title)
    {
        var point = TitleOf(Row(title));
        _window.MouseDown(point, MouseButton.Right);
        _window.MouseUp(point, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        var menu = _window.GetVisualDescendants().OfType<TreeView>().Single().ContextMenu!;
        Assert.True(menu.IsOpen);
        return menu.Items.OfType<MenuItem>().Where(i => i.IsVisible).ToDictionary(i => (string)i.Header!);
    }

    private static void ClickItem(MenuItem item)
    {
        Assert.True(item.IsEffectivelyEnabled);
        var root = TopLevel.GetTopLevel(item)!;
        var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), root)!.Value;
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public Task Tree_menu_connects_edits_and_disconnects_the_connection_under_the_pointer() => InWindow(async () =>
    {
        var connection = (ConnectionNodeViewModel)_main.Connections[0];
        _main.SelectedNode = null;
        Dispatcher.UIThread.RunJobs();

        var items = RightClick("dev");
        Assert.Same(connection, _main.SelectedNode);
        Assert.Equal(
            ["Connect", "Edit connection…", "Delete connection…", "Move up", "Move down", "New query", "Open SQL file…", "Refresh", "Backup…", "Restore…", "New connection…"],
            items.Keys);
        ClickItem(items["Connect"]);
        await (_main.ConnectCommand.ExecutionTask ?? Task.CompletedTask);
        Dispatcher.UIThread.RunJobs();
        Assert.True(connection.IsConnected);

        items = RightClick("dev");
        Assert.DoesNotContain("Connect", items.Keys);
        ConnectionDialogViewModel? edited = null;
        _main.ShowConnectionDialog = dialog =>
        {
            edited = dialog;
            return Task.FromResult<ConnectionProfile?>(null);
        };
        ClickItem(items["Edit connection…"]);
        Assert.Equal("dev", edited?.Name);
        Assert.True(connection.IsConnected);

        ClickItem(RightClick("dev")["Disconnect"]);
        await (_main.DisconnectCommand.ExecutionTask ?? Task.CompletedTask);
        Dispatcher.UIThread.RunJobs();
        Assert.False(connection.IsConnected);
        Assert.Contains("Connect", RightClick("dev").Keys);
    });

    [Fact]
    public Task Tree_menu_of_a_table_views_its_data_and_leaves_the_connection_alone() => InWindow(async () =>
    {
        await ShowOrdersTable();

        var items = RightClick("orders");
        Assert.Equal(["View data", "New query", "Open SQL file…", "Refresh", "Backup…", "Restore…", "New connection…"], items.Keys);

        ClickItem(items["View data"]);
        await LoadingDone();
        Assert.Equal("orders", TableTab.Table.Name);
    });

    [Fact]
    public Task Alt_and_the_arrows_move_the_connection_in_the_tree() => InWindow(() =>
    {
        _manager.Save(new ConnectionProfile { Name = "added later", ProviderId = "fake" });
        _main.Connections.Add(new MainViewModel(_manager).Connections[1]);
        _main.SelectedNode = _main.Connections[1];
        Dispatcher.UIThread.RunJobs();
        _window.GetVisualDescendants().OfType<TreeViewItem>().Last().Focus();
        Dispatcher.UIThread.RunJobs();

        Press(PhysicalKey.ArrowUp, RawInputModifiers.Alt);
        Assert.Equal(["added later", "dev"], _main.Connections.Select(c => c.Title));
        Assert.Equal("added later", _main.SelectedNode?.Title);

        Press(PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        Assert.Equal(["dev", "added later"], _main.Connections.Select(c => c.Title));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Delete_key_asks_to_delete_the_connection_only_from_the_tree() => InWindow(() =>
    {
        int asked = 0;
        _main.Confirm = _ =>
        {
            asked++;
            return Task.FromResult(false);
        };
        Press(PhysicalKey.T, Ctrl);
        Editor.Text = "abc";

        Press(PhysicalKey.Delete);
        Assert.Equal((0, "bc"), (asked, Editor.Text));

        FocusTree();
        Press(PhysicalKey.Delete);
        Assert.Equal(1, asked);
        return Task.CompletedTask;
    });

    [Fact]
    public async Task On_a_mac_the_shortcuts_use_cmd_and_ctrl_space_stays()
    {
        const RawInputModifiers Cmd = RawInputModifiers.Meta;
        Shortcuts.UseMacKeys = true;
        try
        {
            await InWindow(async () =>
            {
                Press(PhysicalKey.T, Ctrl);
                Assert.Empty(_main.Tabs);

                Press(PhysicalKey.T, Cmd);

                // Every shortcut on screen, the query tab's included, uses Cmd: none was left on Ctrl but Ctrl+Space.
                var gestures = _window.GetVisualDescendants().Prepend(_window)
                    .SelectMany(v => v switch
                    {
                        Button { HotKey: { } hotKey } => [hotKey],
                        InputElement input => input.KeyBindings.Select(b => b.Gesture).OfType<KeyGesture>(),
                        _ => [],
                    })
                    .ToList();
                Assert.Contains(gestures, g => g.Key == Key.S && g.KeyModifiers == KeyModifiers.Meta);
                Assert.DoesNotContain(gestures, g => g.KeyModifiers.HasFlag(KeyModifiers.Control) && g.Key != Key.Space);
                Editor.Text = "select 1";
                Press(PhysicalKey.Enter, Cmd);
                await (QueryTab.RunCommand.ExecutionTask ?? Task.CompletedTask);
                Assert.Equal(["select 1"], _provider.Executed);
                Assert.Equal("select 1", Editor.Text);

                Press(PhysicalKey.W, Cmd);
                Assert.Empty(_main.Tabs);

                // A Mac keyboard has no Insert, and its delete key is Backspace.
                int asked = 0;
                _main.Confirm = _ =>
                {
                    asked++;
                    return Task.FromResult(false);
                };
                FocusTree();
                Press(PhysicalKey.Backspace, Cmd);
                Assert.Equal(1, asked);
            });

            Assert.True(Shortcuts.IsDelete(Key.Back, KeyModifiers.Meta));
            Assert.True(Shortcuts.IsDelete(Key.Delete, KeyModifiers.None)); // fn+Delete, or a PC keyboard
            Assert.False(Shortcuts.IsDelete(Key.Back, KeyModifiers.None));
            Assert.True(Shortcuts.IsInsert(Key.I, KeyModifiers.Meta));
            Assert.Equal("Cmd+I, in the rows", Shortcuts.ForDisplay("Insert, in the rows"));
            Assert.Contains(HelpDialog.Shortcuts, s => s is { Action: "Delete connection", Keys: "Cmd+Delete (in the tree)" });
            Assert.Contains(HelpDialog.Shortcuts, s => s.Keys == "Option+Up or Option+Down (in the tree)");

            Assert.Equal(KeyModifiers.Control, Shortcuts.Gesture("Ctrl+Space").KeyModifiers);
            Assert.Equal("Cmd+T, then F5 to run", Shortcuts.ForDisplay("Ctrl+T, then F5 to run"));
            Assert.Equal("Ctrl+Space in a query", Shortcuts.ForDisplay("Ctrl+Space in a query"));
            Assert.Contains(HelpDialog.Shortcuts, s => s is { Action: "Close tab", Keys: "Cmd+W" });
        }
        finally
        {
            Shortcuts.UseMacKeys = false;
        }
        Assert.Contains(HelpDialog.Shortcuts, s => s is { Action: "Close tab", Keys: "Ctrl+W" });
        Assert.False(Shortcuts.IsInsert(Key.I, KeyModifiers.Meta));
        Assert.Equal("Insert, in the rows", Shortcuts.ForDisplay("Insert, in the rows"));
    }

    /// <summary>
    /// A shortcut written as HotKey="Ctrl+S" stays Ctrl on a Mac. Views that the tests do not open are covered here,
    /// so that a new shortcut cannot miss the Mac until the Mac runner finds it.
    /// </summary>
    [Fact]
    public void Every_ctrl_shortcut_in_the_views_becomes_cmd_on_a_mac()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "BeharDB.slnx")))
        {
            root = root.Parent;
        }
        Assert.NotNull(root);

        var raw = Directory.EnumerateFiles(Path.Combine(root.FullName, "src", "BeharDB.App"), "*.axaml", SearchOption.AllDirectories)
            .SelectMany(file => File.ReadLines(file).Select((line, i) => (file: Path.GetFileName(file), line: i + 1, text: line)))
            .Where(l => System.Text.RegularExpressions.Regex.IsMatch(l.text, @"(HotKey|Gesture)=""Ctrl\+"))
            .Select(l => $"{l.file}:{l.line}");
        Assert.Empty(raw); // write {views:Shortcut Ctrl+...} instead
    }
}
