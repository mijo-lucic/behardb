using BeharDB.App.ViewModels;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using BeharDB.Providers.ContractTests;

namespace BeharDB.App.Tests;

/// <summary>A small editable table for tests: id (key), name, qty with a default, total set by the server, and a blob.</summary>
internal static class ItemsTable
{
    public static readonly DbObjectNode Node = new(DbObjectKind.Table, "items", "shop");

    public static readonly ColumnInfo[] Columns =
    [
        new("id", "integer", typeof(int)), new("name", "text", typeof(string)), new("qty", "integer", typeof(int)),
        new("total", "integer", typeof(int)), new("photo", "bytea", typeof(byte[])),
        new("active", "boolean", typeof(bool)), new("due", "date", typeof(DateOnly)),
    ];

    public static void AddTo(FakeDatabaseProvider provider)
    {
        provider.PrimaryKeys["items"] = ["id"];
        provider.Columns["items"] =
        [
            new("id", IsNullable: false, HasDefault: false, IsReadOnly: false),
            new("name", IsNullable: true, HasDefault: false, IsReadOnly: false),
            new("qty", IsNullable: true, HasDefault: true, IsReadOnly: false),
            new("total", IsNullable: true, HasDefault: true, IsReadOnly: true),
            new("photo", IsNullable: true, HasDefault: false, IsReadOnly: false),
            new("active", IsNullable: true, HasDefault: true, IsReadOnly: false),
            new("due", IsNullable: true, HasDefault: true, IsReadOnly: false),
        ];
        provider.Execute = (_, _) => Page();
    }

    public static IAsyncEnumerable<QueryEvent> Page() => new QueryEvent[]
    {
        new ResultSetStarted(Columns),
        new RowBatch([
            [1, "one", 10, 20, new byte[] { 1 }, false, new DateOnly(2026, 12, 28)],
            [2, null, 20, 40, null, true, null],
            [3, "three", null, null, null, null, new DateOnly(2028, 2, 29)],
        ]),
        new StatementCompleted(0, TimeSpan.FromMilliseconds(3)),
    }.ToAsyncEnumerable();
}

public class TableEditTests
{
    private const int Id = 0, Name = 1, Qty = 2, Total = 3, Photo = 4;

    private readonly FakeDatabaseProvider _provider = new();
    private readonly ConnectionManager _manager;
    private readonly ConnectionProfile _profile = new() { Name = "dev", ProviderId = "fake" };
    private readonly List<string> _questions = [];
    private bool _answer;

    public TableEditTests()
    {
        ItemsTable.AddTo(_provider);
        _manager = new ConnectionManager(new ProviderRegistry([_provider]), new InMemoryProfileStore(), new InMemorySecretStore());
        _manager.Save(_profile);
    }

    private async Task<TableDataTabViewModel> LoadedTab(DbObjectNode? table = null, bool editMode = true)
    {
        var tab = new TableDataTabViewModel(table ?? ItemsTable.Node, _profile, _manager) { Confirm = Ask };
        await tab.RefreshCommand.ExecuteAsync(null);
        if (editMode && tab.ToggleEditModeCommand.CanExecute(null))
        {
            await tab.ToggleEditModeCommand.ExecuteAsync(null);
        }
        return tab;
    }

    private Task<bool> Ask(string question)
    {
        _questions.Add(question);
        return Task.FromResult(_answer);
    }

    private static TableEdits Edits(TableDataTabViewModel tab) => tab.Data!.Edits!;

    private static ResultRow Row(TableDataTabViewModel tab, int index) => tab.Data!.Rows[index];

    private static void Type(TableDataTabViewModel tab, int row, int column, string text) => Edits(tab).SetText(Row(tab, row), column, text);

    /// <summary>The changes of the last save, in short form.</summary>
    private string[] Saved() => _provider.Saves[^1].Rows.Select(change => change switch
    {
        RowInsert i => $"insert {Values(i.Values)}",
        RowUpdate u => $"update {Loaded(u.Key)} if {Loaded(u.Expected)} set {Values(u.Values)}",
        RowDelete d => $"delete {Loaded(d.Key)}",
        _ => "?",
    }).ToArray();

    private static string Values(IEnumerable<NewValue> values) => string.Join(",", values.Select(v => $"{v.Column}={v.Text ?? "<null>"}"));

    private static string Loaded(IEnumerable<LoadedValue> values) => string.Join(",", values.Select(v => $"{v.Column.Name}={v.Value ?? "<null>"}"));

    // ---- what can be edited ----

    [Theory]
    [InlineData(DbObjectKind.View, true, "Read-only: this is a view.")]
    [InlineData(DbObjectKind.MaterializedView, true, "Read-only: this is a view.")]
    [InlineData(DbObjectKind.Table, false, "Read-only: the table has no primary key.")]
    public async Task Views_and_tables_without_a_key_are_read_only_and_say_so(DbObjectKind kind, bool hasKey, string expected)
    {
        if (!hasKey)
        {
            _provider.PrimaryKeys.Clear();
        }

        var tab = await LoadedTab(new DbObjectNode(kind, "items", "shop"));

        Assert.Null(tab.Data!.Edits);
        Assert.False(tab.ToggleEditModeCommand.CanExecute(null));
        Assert.EndsWith(expected, tab.StatusText);
        Assert.False(tab.AddRowCommand.CanExecute(null));
        Assert.False(tab.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task Cells_that_cannot_be_saved_back_say_why()
    {
        var tab = await LoadedTab();
        var edits = Edits(tab);

        Assert.Null(edits.WhyReadOnly(Row(tab, 0), Id));
        Assert.Null(edits.WhyReadOnly(Row(tab, 0), Name));
        Assert.Contains("Only the database can set total", edits.WhyReadOnly(Row(tab, 0), Total));
        Assert.Contains("bytea can only be viewed", edits.WhyReadOnly(Row(tab, 0), Photo));
        Assert.Null(edits.WhyReadOnly(Row(tab, 1), Photo)); // NULL: nothing to lose

        Type(tab, 0, Total, "5");
        Assert.False(edits.HasChanges);
    }

    [Fact]
    public async Task Row_whose_key_has_no_text_cannot_be_changed_or_deleted()
    {
        _provider.PrimaryKeys["items"] = ["photo"];
        var tab = await LoadedTab();

        Assert.Contains("primary key", Edits(tab).WhyReadOnly(Row(tab, 0), Name));
        tab.Data!.SelectedRows = [Row(tab, 0)];
        tab.DeleteRowsCommand.Execute(null);

        Assert.False(Edits(tab).HasChanges);
        Assert.Contains("primary key", tab.StatusText);
    }

    // ---- edit mode ----

    [Fact]
    public async Task Table_opens_read_only_until_edit_mode_is_turned_on()
    {
        var tab = await LoadedTab(editMode: false);
        tab.Data!.SelectedRows = [Row(tab, 0)];
        tab.Data.CurrentCell = (Row(tab, 0), Name);
        bool[] Available() =>
        [
            tab.Data.IsEditable, tab.AddRowCommand.CanExecute(null), tab.DeleteRowsCommand.CanExecute(null), tab.SetNullCommand.CanExecute(null),
        ];
        Assert.False(tab.IsEditMode);
        Assert.All(Available(), Assert.False);

        await tab.ToggleEditModeCommand.ExecuteAsync(null);
        Assert.All(Available(), Assert.True);

        await tab.ToggleEditModeCommand.ExecuteAsync(null);
        Assert.All(Available(), Assert.False);
        Assert.Empty(_questions); // nothing was changed
    }

    [Fact]
    public async Task Edit_mode_stays_on_after_saving_and_refreshing_and_goes_with_the_key()
    {
        var tab = await LoadedTab();
        Type(tab, 0, Name, "uno");
        await tab.SaveCommand.ExecuteAsync(null);
        await tab.RefreshCommand.ExecuteAsync(null);
        Assert.True(tab.IsEditMode && tab.Data!.IsEditable);

        _provider.PrimaryKeys.Clear();
        await tab.RefreshCommand.ExecuteAsync(null);
        Assert.False(tab.IsEditMode || tab.Data!.IsEditable);
    }

    [Fact]
    public async Task Turning_edit_mode_off_asks_before_it_discards_changes()
    {
        var tab = await LoadedTab();
        Type(tab, 0, Name, "uno");

        await tab.ToggleEditModeCommand.ExecuteAsync(null);
        Assert.True(tab.IsEditMode);
        Assert.Equal("uno", Row(tab, 0)[Name]);

        _answer = true;
        await tab.ToggleEditModeCommand.ExecuteAsync(null);
        Assert.False(tab.IsEditMode);
        Assert.Equal("one", Row(tab, 0)[Name]);
        Assert.False(tab.HasUnsavedChanges);
        Assert.Equal(2, _questions.Count);
        Assert.Empty(_provider.Saves);
    }

    // ---- tracking ----

    [Fact]
    public async Task Typing_marks_the_row_and_typing_the_old_value_again_unmarks_it()
    {
        var tab = await LoadedTab();
        Assert.False(tab.SaveCommand.CanExecute(null));

        Type(tab, 0, Name, "uno");
        Type(tab, 0, Qty, "11");
        Type(tab, 1, Qty, "21");

        Assert.Equal("2 rows not saved", tab.ChangesText);
        Assert.True(tab.HasUnsavedChanges);
        Assert.True(tab.SaveCommand.CanExecute(null));
        Assert.Equal("uno", Row(tab, 0)[Name]);
        Assert.Equal("one", Row(tab, 0).Loaded[Name]);

        Type(tab, 0, Name, "one");
        Type(tab, 0, Qty, "10");
        Assert.Equal("1 row not saved", tab.ChangesText);
        Type(tab, 1, Qty, "20");
        Assert.Equal("", tab.ChangesText);
        Assert.False(tab.HasUnsavedChanges);
    }

    [Fact]
    public async Task Empty_text_is_kept_for_text_and_becomes_null_for_other_types()
    {
        var tab = await LoadedTab();

        Type(tab, 0, Name, "");
        Type(tab, 0, Qty, "");
        Type(tab, 1, Name, ""); // was NULL
        Type(tab, 2, Qty, ""); // was NULL already
        await tab.SaveCommand.ExecuteAsync(null);

        Assert.Equal(["update id=1 if name=one,qty=10 set name=,qty=<null>", "update id=2 if name=<null> set name="], Saved());
    }

    [Fact]
    public async Task Set_null_works_on_the_current_cell_unless_the_column_needs_a_value()
    {
        var tab = await LoadedTab();
        Assert.False(tab.SetNullCommand.CanExecute(null));
        foreach (int column in new[] { Id, Total })
        {
            tab.Data!.CurrentCell = (Row(tab, 0), column);
            Assert.False(tab.SetNullCommand.CanExecute(null));
        }

        tab.Data!.CurrentCell = (Row(tab, 0), Name);
        tab.SetNullCommand.Execute(null);

        Assert.Null(Row(tab, 0)[Name]);
        Assert.Equal(new CellEdit(null), Row(tab, 0).EditOf(Name));
    }

    [Fact]
    public async Task Discard_puts_everything_back()
    {
        var tab = await LoadedTab();
        Type(tab, 0, Name, "uno");
        tab.Data!.SelectedRows = [Row(tab, 1)];
        tab.DeleteRowsCommand.Execute(null);
        tab.AddRowCommand.Execute(null);
        Assert.Equal("3 rows not saved", tab.ChangesText);

        tab.DiscardCommand.Execute(null);

        Assert.False(tab.HasUnsavedChanges);
        Assert.Equal(3, tab.Data.Rows.Count);
        Assert.Equal("one", Row(tab, 0)[Name]);
        Assert.False(Row(tab, 1).IsDeleted);
        Assert.Empty(_provider.Saves);
    }

    // ---- adding and deleting ----

    [Fact]
    public async Task New_row_sends_only_the_cells_that_were_filled_in()
    {
        var tab = await LoadedTab();
        (ResultRow Row, int? Column)? shown = null;
        tab.Data!.ShowRow = (row, column) => shown = (row, column);

        tab.AddRowCommand.Execute(null);

        var added = tab.Data.Rows[^1];
        Assert.Equal((added, Id), shown);
        Assert.Equal([null, null, "DEFAULT", "DEFAULT", null], Enumerable.Range(0, 5).Select(i => added[i]?.ToString()));

        Type(tab, 3, Id, "4");
        Type(tab, 3, Name, "");
        await tab.SaveCommand.ExecuteAsync(null);
        Assert.Equal(["insert id=4,name="], Saved());
    }

    [Fact]
    public async Task Null_in_a_new_row_overrides_the_default()
    {
        var tab = await LoadedTab();
        tab.AddRowCommand.Execute(null);
        Edits(tab).SetNull(tab.Data!.Rows[^1], Qty);

        await tab.SaveCommand.ExecuteAsync(null);

        Assert.Equal(["insert qty=<null>"], Saved());
    }

    [Fact]
    public async Task Deleting_marks_rows_deleting_again_unmarks_them_and_new_rows_just_go()
    {
        var tab = await LoadedTab();
        tab.AddRowCommand.Execute(null);
        Type(tab, 0, Name, "uno");
        tab.Data!.SelectedRows = [Row(tab, 0), Row(tab, 2), Row(tab, 3)];

        tab.DeleteRowsCommand.Execute(null);
        Assert.Equal(3, tab.Data.Rows.Count);
        Assert.Contains("marked for deletion", Edits(tab).WhyReadOnly(Row(tab, 0), Name));

        tab.Data.SelectedRows = [Row(tab, 2)];
        tab.DeleteRowsCommand.Execute(null);
        Assert.False(Row(tab, 2).IsDeleted);

        await tab.SaveCommand.ExecuteAsync(null);
        Assert.Equal(["delete id=1"], Saved());
    }

    // ---- saving ----

    [Fact]
    public async Task Save_sends_one_set_of_changes_then_loads_the_page_again()
    {
        var tab = await LoadedTab();
        var data = tab.Data;
        Type(tab, 0, Id, "100"); // the old key finds the row
        Type(tab, 0, Qty, "11");
        Type(tab, 1, Name, "two");

        await tab.SaveCommand.ExecuteAsync(null);

        var changes = Assert.Single(_provider.Saves);
        Assert.Equal(("shop", "items"), (changes.Schema, changes.Name));
        Assert.Equal(["update id=1 if qty=10 set id=100,qty=11", "update id=2 if name=<null> set name=two"], Saved());
        Assert.Equal(2, _provider.Executed.Count);
        Assert.StartsWith("Saved 2 rows. Rows 1–3.", tab.StatusText);
        Assert.False(tab.HasUnsavedChanges);
        Assert.Same(data, tab.Data);
        Assert.Null(Edits(tab).WhyReadOnly(Row(tab, 0), Name));
        Assert.Empty(_questions);
    }

    [Fact]
    public async Task Failed_save_keeps_the_changes_shows_the_row_and_can_be_repeated()
    {
        var tab = await LoadedTab();
        ResultRow? shown = null;
        tab.Data!.ShowRow = (row, _) => shown = row;
        Type(tab, 0, Name, "uno");
        Type(tab, 1, Qty, "many");
        _provider.Save = (_, _) => Task.FromResult<SaveFailure?>(new SaveFailure(1, "invalid input syntax for type integer: \"many\"", "22P02"));

        await tab.SaveCommand.ExecuteAsync(null);

        Assert.Equal("invalid input syntax for type integer: \"many\"", tab.ErrorText);
        Assert.StartsWith("Nothing was saved.", tab.StatusText);
        Assert.Equal("2 rows not saved", tab.ChangesText);
        Assert.Equal([false, true, false], tab.Data.Rows.Select(r => r.HasFailed));
        Assert.Same(Row(tab, 1), shown);
        Assert.Single(_provider.Executed); // did not reload

        Type(tab, 1, Qty, "5");
        Assert.False(Row(tab, 1).HasFailed);
        _provider.Save = null;
        await tab.SaveCommand.ExecuteAsync(null);
        Assert.False(tab.HasError);
        Assert.Equal(2, Saved().Length);
        Assert.Equal(1, _provider.OpenCount);
    }

    [Fact]
    public async Task Saved_changes_are_never_sent_again_when_only_the_reload_fails()
    {
        var tab = await LoadedTab();
        Type(tab, 0, Name, "uno");
        tab.Data!.SelectedRows = [Row(tab, 1)];
        tab.DeleteRowsCommand.Execute(null);
        tab.AddRowCommand.Execute(null);
        _provider.Execute = (_, _) => FakeTable.Fail("permission denied");

        await tab.SaveCommand.ExecuteAsync(null);

        Assert.StartsWith("Saved 3 rows. The rows could not be loaded again", tab.StatusText);
        Assert.Equal("permission denied", tab.ErrorText);
        Assert.Equal(["uno", "three", null], tab.Data.Rows.Select(r => r[Name]));
        Assert.False(tab.HasUnsavedChanges);
        Assert.False(tab.SaveCommand.CanExecute(null));
        Assert.False(tab.AddRowCommand.CanExecute(null));
        Assert.Contains("Refresh", Edits(tab).WhyReadOnly(Row(tab, 0), Name));

        _provider.Execute = (_, _) => ItemsTable.Page();
        await tab.RefreshCommand.ExecuteAsync(null);
        Assert.True(tab.AddRowCommand.CanExecute(null));
        Assert.Single(_provider.Saves);
    }

    [Fact]
    public async Task Lost_connection_keeps_the_changes_and_the_next_save_reconnects()
    {
        var tab = await LoadedTab();
        Type(tab, 0, Name, "uno");
        _provider.Save = (_, _) => throw new IOException("connection reset");

        await tab.SaveCommand.ExecuteAsync(null);
        Assert.Equal("connection reset", tab.ErrorText);
        Assert.Contains("Nothing was saved", tab.StatusText);

        _provider.Save = (_, _) => throw new SaveOutcomeUnknownException(new IOException("connection reset"));
        await tab.SaveCommand.ExecuteAsync(null);
        Assert.Contains("may have been saved", tab.StatusText);
        Assert.True(tab.HasUnsavedChanges);

        _provider.Save = null;
        await tab.SaveCommand.ExecuteAsync(null);
        Assert.False(tab.HasUnsavedChanges);
        Assert.Equal(3, _provider.OpenCount);
    }

    [Fact]
    public async Task Cancelling_a_save_keeps_the_changes_and_nothing_can_be_edited_meanwhile()
    {
        var tab = await LoadedTab();
        Type(tab, 0, Name, "uno");
        _provider.Save = async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return null;
        };
        var saving = tab.SaveCommand.ExecuteAsync(null);
        Assert.NotNull(Edits(tab).WhyReadOnly(Row(tab, 0), Name));
        Assert.False(tab.AddRowCommand.CanExecute(null));
        Assert.False(await tab.ConfirmCloseAsync());
        Assert.Contains("still being saved", Assert.Single(_questions));

        await tab.CancelCommand.ExecuteAsync(null);
        await saving.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("Cancelled. Nothing was saved.", tab.StatusText);
        Assert.Equal("1 row not saved", tab.ChangesText);
        Assert.Null(Edits(tab).WhyReadOnly(Row(tab, 0), Name));
    }

    // ---- leaving with unsaved changes ----

    public static TheoryData<string> Leaving => ["refresh", "next", "previous", "sort", "filter", "clear"];

    [Theory]
    [MemberData(nameof(Leaving))]
    public async Task Leaving_the_page_asks_once_and_no_keeps_everything(string action)
    {
        var tab = await LoadedTab();
        if (action == "previous")
        {
            tab.HasNextPage = true;
            await tab.NextPageCommand.ExecuteAsync(null);
        }
        tab.HasNextPage = true;
        tab.FilterText = "id > 0";
        Type(tab, 0, Name, "uno");
        int loads = _provider.Executed.Count;
        Task Leave() => action switch
        {
            "refresh" => tab.RefreshCommand.ExecuteAsync(null),
            "next" => tab.NextPageCommand.ExecuteAsync(null),
            "previous" => tab.PreviousPageCommand.ExecuteAsync(null),
            "sort" => tab.SortCommand.ExecuteAsync("name"),
            "filter" => tab.ApplyFilterCommand.ExecuteAsync(null),
            _ => tab.ClearFilterCommand.ExecuteAsync(null),
        };

        await Leave();
        Assert.Equal(["Discard the unsaved changes to 1 row of shop.items?"], _questions);
        Assert.Equal(loads, _provider.Executed.Count);
        Assert.Equal("uno", Row(tab, 0)[Name]);
        Assert.Equal("id > 0", tab.FilterText);

        _answer = true;
        await Leave();
        Assert.Equal(2, _questions.Count);
        Assert.Equal(loads + 1, _provider.Executed.Count);
        Assert.Equal("one", Row(tab, 0)[Name]);
        Assert.False(tab.HasUnsavedChanges);

        await tab.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(2, _questions.Count); // nothing left to ask about
    }

    [Fact]
    public async Task Changes_stay_when_the_page_that_should_replace_them_fails_to_load()
    {
        _answer = true;
        var tab = await LoadedTab();
        Type(tab, 0, Name, "uno");
        _provider.Execute = (_, _) => FakeTable.Fail("permission denied");

        await tab.RefreshCommand.ExecuteAsync(null);

        Assert.Equal("uno", Row(tab, 0)[Name]);
        Assert.True(tab.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task Text_still_in_an_open_editor_counts_and_is_saved()
    {
        var tab = await LoadedTab();
        tab.Data!.FinishCellEdit = () =>
        {
            Type(tab, 0, Name, "typed");
            Edits(tab).HasOpenEdit = false;
        };
        Edits(tab).HasOpenEdit = true;
        Assert.True(tab.HasUnsavedChanges);
        Assert.True(tab.SaveCommand.CanExecute(null));

        await tab.SaveCommand.ExecuteAsync(null);

        Assert.Equal(["update id=1 if name=one set name=typed"], Saved());
    }

    [Fact]
    public async Task Closing_a_tab_or_the_window_asks_first()
    {
        _provider.Tree[""] = [ItemsTable.Node];
        var main = new MainViewModel(_manager) { Confirm = Ask };
        await main.Connections[0].EnsureLoadedAsync();
        Assert.True(await main.ConfirmExitAsync());
        main.OpenTableDataCommand.Execute(main.Connections[0].Children[0]);
        var tab = Assert.IsType<TableDataTabViewModel>(main.SelectedTab);
        await (tab.RefreshCommand.ExecutionTask ?? Task.CompletedTask);
        tab.ToggleEditModeCommand.Execute(null);
        Type(tab, 0, Name, "uno");

        tab.CloseCommand.Execute(null);
        Assert.Single(main.Tabs);
        Assert.False(await main.ConfirmExitAsync());
        Assert.Contains("unsaved changes in items", _questions[^1]);

        _answer = true;
        Assert.True(await main.ConfirmExitAsync());
        tab.CloseCommand.Execute(null);
        Assert.Empty(main.Tabs);
        Assert.Equal((2, 1), (_provider.OpenCount, _provider.DisposeCount)); // the tree keeps its own session
    }
}
