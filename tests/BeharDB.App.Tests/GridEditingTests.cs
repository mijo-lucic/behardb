using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BeharDB.App.ViewModels;
using BeharDB.App.Views;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using BeharDB.Providers.ContractTests;

namespace BeharDB.App.Tests;

/// <summary>Edits a table with real keys and clicks in an offscreen main window.</summary>
[Collection(AvaloniaTestCollection.Name)]
public class GridEditingTests
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;

    private readonly FakeDatabaseProvider _provider = new();
    private readonly ConnectionManager _manager;
    private readonly List<string> _questions = [];
    private bool _answer;
    private MainViewModel _main = null!;
    private MainWindow _window = null!;

    private readonly AvaloniaTestSession _avalonia;

    public GridEditingTests(AvaloniaTestSession avalonia)
    {
        _avalonia = avalonia;
        ItemsTable.AddTo(_provider);
        _provider.Tree[""] = [ItemsTable.Node, new DbObjectNode(DbObjectKind.View, "v", "shop")];
        _manager = new ConnectionManager(new ProviderRegistry([_provider]), new InMemoryProfileStore(), new InMemorySecretStore());
        _manager.Save(new ConnectionProfile { Name = "dev", ProviderId = "fake" });
    }

    private async Task WithTable(Func<Task> test, bool editMode = true)
    {
        await _avalonia.Session.Dispatch(async () =>
        {
            _main = new MainViewModel(_manager);
            _window = new MainWindow { DataContext = _main };
            _main.Confirm = question =>
            {
                _questions.Add(question);
                return Task.FromResult(_answer);
            };
            _window.Show();
            await _main.Connections[0].EnsureLoadedAsync();
            _main.OpenTableDataCommand.Execute(_main.Connections[0].Children[0]);
            await (Tab.RefreshCommand.ExecutionTask ?? Task.CompletedTask);
            Dispatcher.UIThread.RunJobs();
            if (editMode)
            {
                ClickEditMode();
            }
            await test();
            _answer = true;
            _window.Close();
            return true; // makes Dispatch wait for the async body, so its failures are reported
        }, CancellationToken.None);
    }

    private TableDataTabViewModel Tab => Assert.IsType<TableDataTabViewModel>(_main.SelectedTab);

    private ToggleButton EditModeButton => _window.GetVisualDescendants().OfType<TableDataTabView>().Single()
        .GetVisualDescendants().OfType<ToggleButton>().Single(b => ToolTip.GetTip(b) is ActionTip { Title: "Edit mode" });

    private void ClickEditMode()
    {
        var point = EditModeButton.TranslatePoint(new Point(10, 10), _window)!.Value;
        _window.MouseMove(point);
        _window.MouseDown(point, MouseButton.Left);
        _window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private DataGrid Grid => _window.GetVisualDescendants().OfType<DataGrid>().Single();

    private TextBox? Editor => Grid.GetVisualDescendants().OfType<TextBox>().SingleOrDefault();

    private TableCell Cell(int row, int column) => Grid.GetVisualDescendants().OfType<TableCell>()
        .Single(c => c.IsEffectivelyVisible && c.DataContext == Tab.Data!.Rows[row] && Grid.Columns.IndexOf(DataGridColumn.GetColumnContainingElement(c)!) == column);

    private static string? TextOf(TableCell cell) => cell.Children.OfType<TextBlock>().Single().Text;

    private void Press(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        _window.KeyPressQwerty(key, modifiers);
        _window.KeyReleaseQwerty(key, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    private void Click(int row, int column, int times = 1, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        var point = Cell(row, column).TranslatePoint(new Point(5, 5), _window)!.Value;
        for (int i = 0; i < times; i++)
        {
            _window.MouseDown(point, MouseButton.Left, modifiers);
            _window.MouseUp(point, MouseButton.Left, modifiers);
        }
        Dispatcher.UIThread.RunJobs();
    }

    private void Type(string text)
    {
        _window.KeyTextInput(text);
        Dispatcher.UIThread.RunJobs();
    }

    private async Task Saved()
    {
        await (Tab.SaveCommand.ExecutionTask ?? Task.CompletedTask);
        Dispatcher.UIThread.RunJobs();
    }

    private NewValue OnlySavedValue() => Assert.Single(Assert.IsType<RowUpdate>(Assert.Single(Assert.Single(_provider.Saves).Rows)).Values);

    [Fact]
    public Task Keys_and_clicks_change_nothing_until_the_button_is_on() => WithTable(() =>
    {
        void TryEverything()
        {
            Click(0, 1, times: 2);
            Assert.Null(Editor);
            Press(PhysicalKey.F2);
            Assert.Null(Editor);
            Press(PhysicalKey.Delete);
            Press(PhysicalKey.Insert);
            Press(PhysicalKey.Digit0, Ctrl);
            Press(PhysicalKey.S, Ctrl);
            Assert.Equal(3, Tab.Data!.Rows.Count);
            Assert.False(Tab.HasUnsavedChanges);
        }
        Assert.False(EditModeButton.IsChecked);
        TryEverything();
        Save("edit-mode-off-light.png");

        ClickEditMode();
        Assert.True(EditModeButton.IsChecked);
        Click(0, 1, times: 2);
        Assert.NotNull(Editor);
        Press(PhysicalKey.Escape);

        ClickEditMode();
        Assert.False(EditModeButton.IsChecked);
        TryEverything();
        Assert.Empty(_provider.Saves);
        return Task.CompletedTask;
    }, editMode: false);

    [Fact]
    public Task Button_stays_on_when_the_user_keeps_the_changes() => WithTable(() =>
    {
        Click(0, 1, times: 2);
        Type("uno");

        for (int i = 1; i <= 2; i++)
        {
            ClickEditMode();
            Assert.Equal(i, _questions.Count);
            Assert.True(EditModeButton.IsChecked);
            Assert.Equal("uno", TextOf(Cell(0, 1)));
        }

        _answer = true;
        ClickEditMode();
        Assert.False(EditModeButton.IsChecked);
        Assert.Equal("one", TextOf(Cell(0, 1)));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Button_shows_the_mode_of_its_own_tab() => WithTable(() =>
    {
        var first = Tab;
        _main.OpenTableDataCommand.Execute(_main.Connections[0].Children[1]); // a view
        Dispatcher.UIThread.RunJobs();
        Assert.False(EditModeButton.IsChecked);
        Assert.False(EditModeButton.IsEffectivelyEnabled);

        _main.SelectedTab = first;
        Dispatcher.UIThread.RunJobs();
        Assert.True(EditModeButton.IsChecked);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Double_click_type_enter_and_ctrl_s_saves_the_cell() => WithTable(async () =>
    {
        Click(0, 1, times: 2);
        Assert.Equal("one", Editor!.Text);
        Type("uno"); // replaces the selected text
        Press(PhysicalKey.Enter);
        Assert.Null(Editor);
        Assert.Equal("uno", TextOf(Cell(0, 1)));
        Assert.Contains("edited", Cell(0, 1).Classes);
        Assert.DoesNotContain("edited", Cell(0, 2).Classes);
        Assert.True(_main.HasUnsavedChanges);

        Press(PhysicalKey.S, Ctrl);
        await Saved();

        Assert.Equal(new NewValue("name", "uno"), OnlySavedValue());
        Assert.DoesNotContain("edited", Cell(0, 1).Classes);
    });

    [Fact]
    public Task Ctrl_s_saves_the_text_of_an_editor_that_is_still_open() => WithTable(async () =>
    {
        Click(0, 1);
        Press(PhysicalKey.F2);
        Type("uno");

        Press(PhysicalKey.S, Ctrl);
        await Saved();

        Assert.Equal(new NewValue("name", "uno"), OnlySavedValue());
        Assert.Null(Editor);
    });

    [Fact]
    public Task Escape_drops_the_typed_text_and_looking_at_a_null_changes_nothing() => WithTable(() =>
    {
        Click(0, 1, times: 2);
        Type("uno");
        Assert.True(Tab.HasUnsavedChanges);
        Press(PhysicalKey.Escape);
        Assert.Null(Editor);
        Assert.Equal("one", TextOf(Cell(0, 1)));
        Assert.False(Tab.HasUnsavedChanges);

        Click(1, 1, times: 2); // NULL
        Assert.Equal("", Editor!.Text ?? "");
        Assert.Equal("NULL", Editor.PlaceholderText);
        Press(PhysicalKey.Enter);
        Assert.Equal("NULL", TextOf(Cell(1, 1)));
        Assert.False(Tab.HasUnsavedChanges);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Null_becomes_an_empty_text_when_something_was_typed_and_removed() => WithTable(() =>
    {
        Click(1, 1, times: 2);
        Type("x");
        Press(PhysicalKey.Backspace);
        Press(PhysicalKey.Enter);

        Assert.Equal(new CellEdit(""), Tab.Data!.Rows[1].EditOf(1));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Line_breaks_survive_an_edit() => WithTable(() =>
    {
        Tab.Data!.Edits!.SetText(Tab.Data.Rows[0], 1, "first\r\nsecond\nthird");
        Click(0, 1, times: 2);
        Press(PhysicalKey.End, Ctrl);
        Type("!");
        Press(PhysicalKey.Enter);

        Assert.Equal("first\r\nsecond\nthird!", Tab.Data.Rows[0][1]);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Delete_edits_text_in_an_editor_and_marks_rows_outside_it() => WithTable(() =>
    {
        Click(0, 1, times: 2);
        Press(PhysicalKey.Delete);
        Assert.Equal("", Editor!.Text ?? "");
        Press(PhysicalKey.Delete); // nothing left to delete in the text
        Assert.False(Tab.Data!.Rows[0].IsDeleted);
        Press(PhysicalKey.Escape);

        Click(0, 1);
        Click(2, 1, modifiers: Ctrl);
        Press(PhysicalKey.Delete);
        Assert.Equal([true, false, true], Tab.Data.Rows.Select(r => r.IsDeleted));
        Assert.Contains("deleted", Cell(0, 1).Classes);
        Assert.Equal(TextDecorations.Strikethrough, Cell(0, 1).Children.OfType<TextBlock>().Single().TextDecorations);

        Press(PhysicalKey.Delete);
        Assert.False(Tab.HasUnsavedChanges);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Insert_adds_a_row_and_starts_editing_it() => WithTable(async () =>
    {
        Click(0, 1);
        Press(PhysicalKey.Insert);
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(Editor);
        Type("4");
        Press(PhysicalKey.S, Ctrl);
        await Saved();

        var insert = Assert.IsType<RowInsert>(Assert.Single(Assert.Single(_provider.Saves).Rows));
        Assert.Equal(new NewValue("id", "4"), Assert.Single(insert.Values));
    });

    [Fact]
    public Task Ctrl_0_sets_null_also_from_an_open_editor() => WithTable(() =>
    {
        Click(0, 1);
        Press(PhysicalKey.Digit0, Ctrl);
        Assert.Equal("NULL", TextOf(Cell(0, 1)));
        Assert.Contains("null", Cell(0, 1).Classes);

        Click(2, 1, times: 2);
        Type("abc");
        Press(PhysicalKey.Digit0, Ctrl);
        Assert.Null(Editor);
        Assert.Equal(new CellEdit(null), Tab.Data!.Rows[2].EditOf(1));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Cell_that_only_the_server_sets_does_not_open_and_says_why() => WithTable(() =>
    {
        Click(0, 3, times: 2);

        Assert.Null(Editor);
        Assert.Equal("Only the database can set total.", Tab.StatusText);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Moved_columns_still_edit_their_own_value() => WithTable(() =>
    {
        Grid.Columns[1].DisplayIndex = 3;
        Dispatcher.UIThread.RunJobs();

        Click(0, 1, times: 2);
        Assert.Equal("one", Editor!.Text);
        Type("uno");
        Press(PhysicalKey.Enter);

        Assert.Equal("uno", Tab.Data!.Rows[0][1]);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)] // the same view shows the other table tab
    [InlineData(true)] // another view takes its place
    public Task Switching_tabs_keeps_the_text_of_an_open_editor(bool toQuery) => WithTable(() =>
    {
        var first = Tab;
        Click(0, 1, times: 2);
        Type("uno");

        if (toQuery)
        {
            _main.SelectedNode = _main.Connections[0];
            _main.NewQueryCommand.Execute(null);
        }
        else
        {
            _main.OpenTableDataCommand.Execute(_main.Connections[0].Children[1]);
        }
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("uno", first.Data!.Rows[0][1]);
        Assert.True(first.HasUnsavedChanges);

        _main.SelectedTab = first;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("uno", TextOf(Cell(0, 1)));
        Assert.Contains("edited", Cell(0, 1).Classes);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Closing_the_window_or_the_tab_asks_while_text_is_unsaved() => WithTable(() =>
    {
        bool closed = false;
        _window.Closed += (_, _) => closed = true;
        Click(0, 1, times: 2);
        Type("uno");

        _window.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.False(closed);
        Press(PhysicalKey.W, Ctrl);
        Assert.Single(_main.Tabs);
        Assert.Equal(2, _questions.Count);

        _answer = true;
        _window.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.True(closed);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public Task Every_state_of_a_cell_is_drawn(string theme) => WithTable(async () =>
    {
        Application.Current!.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        var edits = Tab.Data!.Edits!;
        edits.SetText(Tab.Data.Rows[0], 1, "changed name");
        edits.ToggleDeleted([Tab.Data.Rows[1]]);
        edits.SetText(Tab.Data.Rows[2], 2, "many");
        var added = edits.AddRow();
        edits.SetText(added, 0, "4");
        Click(0, 0);
        Save($"edit-states-{theme}.png");

        _provider.Save = (_, _) => Task.FromResult<SaveFailure?>(new SaveFailure(2, "invalid input syntax for type integer: \"many\"", "22P02"));
        Press(PhysicalKey.S, Ctrl);
        await Saved();
        Click(0, 1, times: 2);
        Save($"edit-failed-{theme}.png");
        Assert.Contains("failed", Cell(2, 2).Classes);
    });

    private void Save(string fileName)
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "screenshots");
        Directory.CreateDirectory(directory);
        Dispatcher.UIThread.RunJobs();
        _window.CaptureRenderedFrame()!.Save(Path.Combine(directory, fileName));
    }
}
