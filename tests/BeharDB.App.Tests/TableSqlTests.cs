using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using BeharDB.App.ViewModels;
using BeharDB.App.Views;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using BeharDB.Providers.ContractTests;

namespace BeharDB.App.Tests;

/// <summary>The SQL behind the rows of a table data tab, which the rows follow while it is edited.</summary>
[Collection(AvaloniaTestCollection.Name)]
public class TableSqlTests
{
    private const string TableSql = "table shop.orders order [id]";

    private static readonly DbObjectNode Orders = new(DbObjectKind.Table, "orders", "shop");

    private readonly FakeDatabaseProvider _provider = new();
    private readonly ConnectionManager _manager;
    private readonly ConnectionProfile _profile = new() { Name = "dev", ProviderId = "fake" };

    private readonly AvaloniaTestSession _avalonia;

    public TableSqlTests(AvaloniaTestSession avalonia)
    {
        _avalonia = avalonia;
        _provider.PrimaryKeys["orders"] = ["id"];
        _provider.Columns["orders"] = [new TableColumn("id", IsNullable: false, HasDefault: false, IsReadOnly: false)];
        _provider.Execute = (statement, _) => FakeTable.Page(statement, 1200);
        _manager = new ConnectionManager(new ProviderRegistry([_provider]), new InMemoryProfileStore(), new InMemorySecretStore());
        _manager.Save(_profile);
    }

    private async Task<TableDataTabViewModel> LoadedTab()
    {
        var tab = new TableDataTabViewModel(Orders, _profile, _manager) { IsSqlVisible = true, TypingPause = TimeSpan.Zero };
        await tab.RefreshCommand.ExecuteAsync(null);
        return tab;
    }

    private static Task Type(TableDataTabViewModel tab, string sql)
    {
        tab.SqlText = sql;
        return tab.LiveRun.WaitAsync(TimeSpan.FromSeconds(10));
    }

    // ---- the SQL follows the rows ----

    [Fact]
    public async Task Sql_shows_the_filter_and_order_of_the_rows_and_runs_nothing_by_itself()
    {
        var tab = await LoadedTab();
        Assert.Equal(TableSql, tab.SqlText);

        await tab.SortCommand.ExecuteAsync("total");
        tab.FilterText = "total > 5";
        await tab.ApplyFilterCommand.ExecuteAsync(null);
        await tab.NextPageCommand.ExecuteAsync(null);
        await tab.LiveRun;

        Assert.Equal("table shop.orders where total > 5 order [total,id]", tab.SqlText);
        Assert.Equal(4, _provider.Executed.Count);
        Assert.False(_provider.LastOptions!.ReadOnly);
        Assert.False(tab.ResetSqlCommand.CanExecute(null));
    }

    // ---- the rows follow the SQL ----

    [Fact]
    public async Task Typed_sql_runs_read_only_and_shows_its_first_page_without_editing()
    {
        var tab = await LoadedTab();
        await tab.ToggleEditModeCommand.ExecuteAsync(null);
        await tab.NextPageCommand.ExecuteAsync(null);

        await Type(tab, "select 1;");

        Assert.Equal("page (select 1) order [] limit 501 offset 0", _provider.Executed[^1]);
        Assert.True(_provider.LastOptions!.ReadOnly);
        Assert.Equal("select 1;", tab.SqlText);
        Assert.Equal(1, tab.Data!.Rows[0][0]);
        Assert.Contains("Read-only: these are the rows of your SQL.", tab.StatusText);
        Assert.False(tab.IsEditMode);
        Assert.False(tab.ToggleEditModeCommand.CanExecute(null));
    }

    [Fact]
    public async Task Only_the_last_text_runs_when_typing_goes_on()
    {
        var tab = await LoadedTab();
        tab.TypingPause = TimeSpan.FromMilliseconds(200);

        tab.SqlText = "sel";
        tab.SqlText = "select";
        await Type(tab, "select 1");

        Assert.Equal(2, _provider.Executed.Count);
        Assert.Contains("(select 1)", _provider.Executed[^1]);
    }

    [Fact]
    public async Task Paging_sorting_and_filtering_work_on_top_of_typed_sql_and_leave_its_text_alone()
    {
        var tab = await LoadedTab();
        await Type(tab, "select 1");

        await tab.NextPageCommand.ExecuteAsync(null);
        await tab.SortCommand.ExecuteAsync("total");
        tab.FilterText = "id > 5";
        await tab.ApplyFilterCommand.ExecuteAsync(null);
        await tab.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(
            [
                "page (select 1) order [] limit 501 offset 500",
                "page (select 1) order [total] limit 501 offset 0",
                "page (select 1) where id > 5 order [total] limit 501 offset 0",
                "page (select 1) where id > 5 order [total] limit 501 offset 0",
            ],
            _provider.Executed[^4..]);
        Assert.Equal("select 1", tab.SqlText);

        await Type(tab, "select 2");
        Assert.Equal("page (select 2) where id > 5 order [] limit 501 offset 0", _provider.Executed[^1]);
        Assert.Equal("id > 5", tab.FilterText);
    }

    [Fact]
    public async Task Filter_that_is_part_of_the_edited_sql_is_not_applied_twice_and_comes_back_on_undo()
    {
        var tab = await LoadedTab();
        tab.FilterText = "id > 5";
        await tab.ApplyFilterCommand.ExecuteAsync(null);
        string sql = tab.SqlText;

        await Type(tab, sql + " x");
        Assert.Equal($"page ({sql} x) order [] limit 501 offset 0", _provider.Executed[^1]);
        Assert.Equal("", tab.FilterText);

        await Type(tab, sql);
        Assert.Equal("page shop.orders where id > 5 order [id] limit 501 offset 0", _provider.Executed[^1]);
        Assert.Equal("id > 5", tab.FilterText);
        Assert.True(tab.ToggleEditModeCommand.CanExecute(null));
    }

    [Fact]
    public async Task Reset_goes_back_to_the_rows_of_the_table()
    {
        var tab = await LoadedTab();
        await Type(tab, "select 1");
        Assert.True(tab.ResetSqlCommand.CanExecute(null));

        await tab.ResetSqlCommand.ExecuteAsync(null);

        Assert.Equal(TableSql, tab.SqlText);
        Assert.Equal("page shop.orders order [id] limit 501 offset 0", _provider.Executed[^1]);
        Assert.False(tab.ResetSqlCommand.CanExecute(null));
        Assert.True(tab.ToggleEditModeCommand.CanExecute(null));
    }

    // ---- mistakes, unsaved changes, slow queries ----

    [Fact]
    public async Task Mistake_keeps_the_rows_and_the_text_and_undoing_it_clears_the_error_without_a_reload()
    {
        var tab = await LoadedTab();
        string status = tab.StatusText;
        _provider.Execute = (_, _) => FakeTable.Fail("syntax error at or near \"selec\"");

        await Type(tab, "selec 1");
        Assert.Equal("syntax error at or near \"selec\"", tab.ErrorText);
        Assert.Equal("selec 1", tab.SqlText);
        Assert.Equal(500, tab.Data!.Rows.Count);
        Assert.True(tab.ToggleEditModeCommand.CanExecute(null)); // still the rows of the table

        int runs = _provider.Executed.Count;
        await Type(tab, TableSql);
        Assert.False(tab.HasError);
        Assert.Equal(status, tab.StatusText);
        Assert.Equal(runs, _provider.Executed.Count);
    }

    [Theory]
    [InlineData("select 1; select 2", true)]
    [InlineData("  ", false)]
    [InlineData(";", false)]
    public async Task More_or_less_than_one_statement_does_not_run(string sql, bool isError)
    {
        var tab = await LoadedTab();

        await Type(tab, sql);

        Assert.Single(_provider.Executed);
        Assert.Equal(isError, tab.HasError);
        Assert.Equal(500, tab.Data!.Rows.Count);
    }

    [Fact]
    public async Task Unsaved_changes_are_not_lost_by_typing_and_F5_asks_first()
    {
        var tab = await LoadedTab();
        await tab.ToggleEditModeCommand.ExecuteAsync(null);
        tab.Data!.Edits!.SetText(tab.Data.Rows[0], 0, "7");
        var questions = new List<string>();
        bool answer = false;
        tab.Confirm = question =>
        {
            questions.Add(question);
            return Task.FromResult(answer);
        };

        await Type(tab, "select 1");
        Assert.Single(_provider.Executed);
        Assert.Empty(questions);
        Assert.Contains("unsaved changes", tab.StatusText);

        await tab.RefreshCommand.ExecuteAsync(null);
        Assert.Single(_provider.Executed);
        Assert.Single(questions);
        Assert.True(tab.HasUnsavedChanges);

        answer = true;
        await tab.RefreshCommand.ExecuteAsync(null);
        Assert.Contains("(select 1)", _provider.Executed[^1]);
        Assert.False(tab.HasUnsavedChanges);
    }

    [Fact]
    public async Task Typing_on_replaces_a_query_that_is_still_running()
    {
        var tab = await LoadedTab();
        var started = new TaskCompletionSource();
        _provider.Execute = (statement, cancel) => statement.Text.Contains("slow")
            ? FakeTable.Hang(started, cancel)
            : FakeTable.Page(statement, 3);
        tab.SqlText = "select slow";
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await Type(tab, "select 1");

        Assert.Equal(1, _provider.CancelCount);
        Assert.Equal(3, tab.Data!.Rows.Count);
        Assert.StartsWith("Rows 1–3.", tab.StatusText);
        Assert.False(tab.IsRunning);
    }

    [Fact]
    public async Task Closing_the_tab_while_typing_runs_nothing()
    {
        var tab = await LoadedTab();
        tab.TypingPause = TimeSpan.FromMilliseconds(100);
        tab.SqlText = "select 1";

        await tab.DisposeAsync();
        await tab.LiveRun.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Single(_provider.Executed);
        Assert.Equal(1, _provider.OpenCount);
    }

    // ---- in the window ----

    private MainViewModel _main = null!;
    private MainWindow _window = null!;

    private async Task InWindow(Func<TableDataTabViewModel, Task> test)
    {
        _provider.Tree[""] = [Orders, new DbObjectNode(DbObjectKind.View, "big_orders", "shop")];
        await _avalonia.Session.Dispatch(async () =>
        {
            _main = new MainViewModel(_manager);
            _window = new MainWindow { DataContext = _main };
            _window.Show();
            _main.Connections[0].IsExpanded = true;
            await _main.Connections[0].EnsureLoadedAsync();
            var tab = await Open(0);
            await test(tab);
            _window.Close();
            return true; // makes Dispatch wait for the async body, so its failures are reported
        }, CancellationToken.None);
    }

    private async Task<TableDataTabViewModel> Open(int index)
    {
        _main.OpenTableDataCommand.Execute(_main.Connections[0].Children[index]);
        var tab = Assert.IsType<TableDataTabViewModel>(_main.SelectedTab);
        await tab.RefreshCommand.ExecutionTask!;
        Dispatcher.UIThread.RunJobs();
        return tab;
    }

    private TextEditor Editor => _window.GetVisualDescendants().OfType<TextEditor>().Single();

    private void Press(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        _window.KeyPressQwerty(key, modifiers);
        _window.KeyReleaseQwerty(key, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    private void ClickSqlButton()
    {
        var button = _window.GetVisualDescendants().OfType<Button>().Single(b => ToolTip.GetTip(b) is ActionTip { Title: "SQL" });
        var point = button.TranslatePoint(new Point(10, 10), _window)!.Value;
        _window.MouseDown(point, MouseButton.Left);
        _window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task Settle(TableDataTabViewModel tab)
    {
        await tab.LiveRun;
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public Task Button_opens_the_editor_and_typing_in_it_changes_the_rows_and_keeps_the_focus() => InWindow(async tab =>
    {
        Assert.Empty(_window.GetVisualDescendants().OfType<TextEditor>());

        ClickSqlButton();
        Assert.Equal(TableSql, Editor.Text);
        Assert.True(Editor.TextArea.IsFocused);
        Assert.True(Editor.Bounds.Height > 80, $"{Editor.Bounds}");

        _provider.Execute = (statement, _) => FakeTable.Page(statement, 2, new ColumnInfo("n", "integer", typeof(int)));
        Editor.SelectAll();
        _window.KeyTextInput("select n");
        await Settle(tab);

        Assert.Equal("select n", Editor.Text);
        Assert.Equal("page (select n) order [] limit 501 offset 0", _provider.Executed[^1]);
        Assert.Equal("n", Assert.Single(_window.GetVisualDescendants().OfType<DataGrid>().Single().Columns).Header);
        Assert.True(Editor.TextArea.IsFocused);
        Assert.Equal(8, Editor.CaretOffset);

        ClickSqlButton();
        Assert.Empty(_window.GetVisualDescendants().OfType<TextEditor>());
        ClickSqlButton();
        Assert.Equal("select n", Editor.Text);
    });

    [Theory]
    [InlineData(PhysicalKey.F5, RawInputModifiers.None)]
    [InlineData(PhysicalKey.Enter, RawInputModifiers.Control)]
    public Task Run_keys_do_not_wait_for_the_pause_run_once_and_add_no_line(PhysicalKey key, RawInputModifiers modifiers) => InWindow(async tab =>
    {
        ClickSqlButton();
        tab.TypingPause = TimeSpan.FromSeconds(60);
        Editor.Text = "select 1";

        Press(key, modifiers);
        await tab.RefreshCommand.ExecutionTask!;
        await Settle(tab);

        Assert.Equal(2, _provider.Executed.Count);
        Assert.Contains("(select 1)", _provider.Executed[^1]);
        Assert.Equal("select 1", Editor.Text);
    });

    [Fact]
    public Task Reset_can_be_undone_in_the_editor() => InWindow(async tab =>
    {
        ClickSqlButton();
        Editor.SelectAll();
        _window.KeyTextInput("select 1");
        await Settle(tab);
        await tab.ResetSqlCommand.ExecuteAsync(null);
        await Settle(tab);
        Assert.Equal(TableSql, Editor.Text);

        Editor.Undo(); // not by key: the editor's own shortcuts work only on the UI thread of the first test
        await Settle(tab);

        Assert.Equal("select 1", Editor.Text);
        Assert.Contains("(select 1)", _provider.Executed[^1]);
    });

    [Fact]
    public Task Editor_can_be_made_taller_and_keeps_its_height_when_hidden() => InWindow(_ =>
    {
        ClickSqlButton();
        double before = Editor.Bounds.Height;
        var splitter = _window.GetVisualDescendants().OfType<TableDataTabView>().Single().GetVisualDescendants().OfType<GridSplitter>().Single();
        var from = splitter.TranslatePoint(new Point(200, 2), _window)!.Value;
        _window.MouseMove(from);
        _window.MouseDown(from, MouseButton.Left);
        _window.MouseMove(from + new Point(0, 80));
        _window.MouseUp(from + new Point(0, 80), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(before + 80, Editor.Bounds.Height, 1.0);

        ClickSqlButton();
        var grid = _window.GetVisualDescendants().OfType<DataGrid>().Single();
        Assert.True(grid.TranslatePoint(default, _window)!.Value.Y < from.Y - 100, "the hidden editor still takes room");
        ClickSqlButton();
        Assert.Equal(before + 80, Editor.Bounds.Height, 1.0);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Each_tab_keeps_its_own_sql() => InWindow(async first =>
    {
        ClickSqlButton();
        Editor.Text = "select 1";
        await Settle(first);
        var second = await Open(1);
        Assert.Empty(_window.GetVisualDescendants().OfType<TextEditor>());
        ClickSqlButton();
        Assert.Equal("table shop.big_orders order []", Editor.Text);

        int runs = _provider.Executed.Count;
        _main.SelectedTab = first;
        Dispatcher.UIThread.RunJobs();
        await Settle(first);
        Assert.Equal("select 1", Editor.Text);
        Assert.Equal("table shop.big_orders order []", second.SqlText);
        Assert.Equal(runs, _provider.Executed.Count); // switching tabs runs nothing
    });

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public Task Sql_pane_renders_with_rows_and_with_an_error_below_it(string theme) => InWindow(async tab =>
    {
        Application.Current!.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        ClickSqlButton();
        Editor.Text = "select id, customer\nfrom \"shop\".\"orders\"\nwhere total > 100 -- large ones\norder by \"id\"";
        await Settle(tab);
        Save($"table-sql-{theme}.png");
        double top = Editor.TranslatePoint(default, _window)!.Value.Y;

        _provider.Execute = (_, _) => FakeTable.Fail("column \"totl\" does not exist");
        Editor.Text = Editor.Text.Replace("total", "totl");
        await Settle(tab);
        Save($"table-sql-error-{theme}.png");
        Assert.True(tab.HasError);
        Assert.Equal(top, Editor.TranslatePoint(default, _window)!.Value.Y); // must not move while typing
    });

    private void Save(string fileName)
    {
        Dispatcher.UIThread.RunJobs();
        string directory = Path.Combine(AppContext.BaseDirectory, "screenshots");
        Directory.CreateDirectory(directory);
        _window.CaptureRenderedFrame()!.Save(Path.Combine(directory, fileName));
    }
}
