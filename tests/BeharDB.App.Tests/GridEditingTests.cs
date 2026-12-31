using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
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

    private CheckBox Active(int row) => Cell(row, 5).Children.OfType<CheckBox>().Single();

    private void ClickActive(int row) => ClickControl(Active(row));

    private void ClickControl(Control control)
    {
        var window = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private const string Payload = """{"name":"Café","items":[{"id":123456789012345678901,"active":true},{"id":42,"active":false}],"note":"[braces] {}","extra":null}""";

    private Task WithJson(Func<Task> test, bool editable = false)
    {
        if (!editable)
        {
            _provider.PrimaryKeys["items"] = [];
        }
        _provider.Columns["items"] =
        [
            new("id", IsNullable: false, HasDefault: false, IsReadOnly: false),
            new("payload", IsNullable: true, HasDefault: true, IsReadOnly: false),
            new("details", IsNullable: true, HasDefault: false, IsReadOnly: false),
        ];
        _provider.Execute = (_, _) => new QueryEvent[]
        {
            new ResultSetStarted([
                new("id", "integer", typeof(int)),
                new("payload", "jsonb", typeof(string)),
                new("details", "json", typeof(string)),
            ]),
            new RowBatch([[1, Payload, "null"], [2, null, "[1,2,3]"]]),
            new StatementCompleted(0, TimeSpan.Zero),
        }.ToAsyncEnumerable();
        return WithTable(test, editMode: editable);
    }

    private JsonViewer Viewer => Assert.IsType<JsonViewer>(Assert.Single(_window.OwnedWindows));

    private Button JsonButton(int row, int column) => Cell(row, column).Children.OfType<Button>().Single();

    [Fact]
    public Task Json_viewer_formats_searches_and_copies_the_original_in_a_read_only_table() => WithJson(async () =>
    {
        Assert.Null(Tab.Data!.Edits);
        Assert.False(JsonButton(1, 1).IsVisible);
        Save("json-cells.png");
        ClickControl(JsonButton(0, 1));
        var viewer = Viewer;
        var editor = viewer.FindControl<AvaloniaEdit.TextEditor>("Editor")!;
        Assert.True(editor.IsReadOnly);
        Assert.Contains(Environment.NewLine, editor.Text);
        Assert.Contains("Café", editor.Text);
        Assert.Contains("123456789012345678901", editor.Text);
        var folds = editor.GetVisualDescendants().OfType<AvaloniaEdit.Folding.FoldingMargin>().Single().FoldingManager;
        Assert.Equal(4, folds.AllFoldings.Count());
        Save("json-viewer.png", viewer);
        ClickControl(viewer.FindControl<Button>("Find")!);
        Assert.True(editor.SearchPanel.IsOpened);
        editor.SearchPanel.SearchPattern = "Café";
        editor.SearchPanel.FindNext(1);
        Assert.Equal("Café", editor.SelectedText);
        editor.SearchPanel.Close();
        ClickControl(viewer.FindControl<ToggleButton>("Original")!);
        Assert.Empty(folds.AllFoldings);
        Assert.Equal(Payload, editor.Text);
        ClickControl(viewer.FindControl<Button>("Copy")!);
        Assert.Equal(Payload, await viewer.Clipboard!.TryGetTextAsync());
        viewer.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(_window.OwnedWindows);

        Click(0, 2);
        Press(PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        Assert.Equal("null", Viewer.FindControl<AvaloniaEdit.TextEditor>("Editor")!.Text);
        Viewer.Close();
        Assert.False(Tab.HasUnsavedChanges);
    });

    [Fact]
    public Task Json_viewer_shows_invalid_unsaved_text_and_leaves_defaults_untouched_on_cancel() => WithJson(() =>
    {
        Click(0, 1, times: 2);
        Type("{invalid");
        Press(PhysicalKey.Enter);
        ClickControl(JsonButton(0, 1));
        Assert.Equal("{invalid", Viewer.FindControl<AvaloniaEdit.TextEditor>("Editor")!.Text);
        Assert.False(Viewer.FindControl<ToggleButton>("Original")!.IsEnabled);
        Assert.Contains("Cannot format", Viewer.FindControl<TextBlock>("Status")!.Text);
        Viewer.Close();
        Assert.Equal("{invalid", Tab.Data!.Rows[0][1]);
        Tab.Data.Edits!.SetText(Tab.Data.Rows[0], 1, """{"edited":true}""");
        Dispatcher.UIThread.RunJobs();
        ClickControl(JsonButton(0, 1));
        Assert.Contains("\"edited\": true", Viewer.FindControl<AvaloniaEdit.TextEditor>("Editor")!.Text);
        Viewer.Close();
        var added = Tab.Data.Edits!.AddRow();
        Dispatcher.UIThread.RunJobs();
        ClickControl(JsonButton(2, 1));
        Assert.Equal("", JsonEditor.Text);
        JsonEditor.Text = "[1, 2]";
        ClickControl(Viewer.FindControl<Button>("Cancel")!);
        Assert.IsType<DefaultValue>(added[1]);
        return Task.CompletedTask;
    }, editable: true);

    private AvaloniaEdit.TextEditor JsonEditor => Viewer.FindControl<AvaloniaEdit.TextEditor>("Editor")!;

    private void ApplyJson() => ClickControl(Viewer.FindControl<Button>("Apply")!);

    [Fact]
    public Task Json_editor_keeps_invalid_drafts_open_then_applies_without_saving() => WithJson(async () =>
    {
        ClickControl(JsonButton(0, 1));
        Assert.False(JsonEditor.IsReadOnly);
        var dialog = Viewer;
        JsonEditor.SelectAll();
        dialog.KeyTextInput("{\n  \"price\": 10,\n}");
        Dispatcher.UIThread.RunJobs();
        Assert.False(dialog.FindControl<ToggleButton>("Original")!.IsEnabled);
        ApplyJson();
        Assert.Same(dialog, Viewer);
        var error = Viewer.FindControl<TextBlock>("ValidationError")!;
        Assert.True(error.IsVisible);
        Assert.Contains("line 3", error.Text);
        Assert.Equal(3, JsonEditor.TextArea.Caret.Line);
        Assert.Equal(Payload, Tab.Data!.Rows[0][1]);
        Assert.False(Tab.HasUnsavedChanges);
        Save("json-validation.png", dialog);

        const string corrected = """{"price":10,"active":false}""";
        JsonEditor.SelectAll();
        dialog.KeyTextInput(corrected);
        Dispatcher.UIThread.RunJobs();
        Assert.False(error.IsVisible);
        ApplyJson();
        Assert.Empty(_window.OwnedWindows);
        Assert.Equal(corrected, Tab.Data.Rows[0][1]);
        Assert.Contains("edited", Cell(0, 1).Classes);
        Assert.Empty(_provider.Saves);
        Press(PhysicalKey.S, Ctrl);
        await Saved();
        Assert.Equal(new NewValue("payload", corrected), OnlySavedValue());
    }, editable: true);

    [Fact]
    public Task Json_editor_respects_mode_unchanged_formatting_and_deleted_rows() => WithJson(() =>
    {
        ClickEditMode();
        ClickControl(JsonButton(0, 1));
        Assert.True(JsonEditor.IsReadOnly);
        Assert.False(Viewer.FindControl<Button>("Apply")!.IsVisible);
        Viewer.Close();
        Dispatcher.UIThread.RunJobs();
        ClickEditMode();
        ClickControl(JsonButton(0, 1));
        Assert.NotEqual(Payload, JsonEditor.Text);
        ApplyJson();
        Assert.Equal(Payload, Tab.Data!.Rows[0][1]);
        Assert.False(Tab.HasUnsavedChanges);

        Tab.Data.Edits!.ToggleDeleted([Tab.Data.Rows[0]]);
        Dispatcher.UIThread.RunJobs();
        ClickControl(JsonButton(0, 1));
        Assert.True(JsonEditor.IsReadOnly);
        Viewer.Close();
        return Task.CompletedTask;
    }, editable: true);

    [Fact]
    public Task Json_editor_distinguishes_an_empty_draft_from_json_null_and_sql_null() => WithJson(() =>
    {
        ClickControl(JsonButton(1, 1));
        Assert.Equal("", JsonEditor.Text);
        ApplyJson();
        Assert.True(Viewer.FindControl<TextBlock>("ValidationError")!.IsVisible);
        JsonEditor.Text = "null";
        Viewer.KeyPressQwerty(PhysicalKey.S, Ctrl);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(_window.OwnedWindows);
        Assert.Equal("null", Tab.Data!.Rows[1][1]);
        Press(PhysicalKey.Digit0, Ctrl);
        Assert.Null(Tab.Data.Rows[1][1]);
        Assert.False(Tab.HasUnsavedChanges);
        return Task.CompletedTask;
    }, editable: true);

    [Fact]
    public Task Json_validation_blocks_the_entire_save_for_an_invalid_inline_edit() => WithJson(async () =>
    {
        Tab.Data!.Edits!.SetText(Tab.Data.Rows[0], 1, "123");
        Click(1, 2, times: 2);
        Type("[1,]");
        Press(PhysicalKey.S, Ctrl);
        await Saved();
        Assert.Empty(_provider.Saves);
        Assert.Contains("details", Tab.ErrorText);
        Assert.Contains("Invalid JSON", Tab.ErrorText);
        Assert.True(Tab.Data.Rows[1].HasFailed);
        Assert.True(Tab.HasUnsavedChanges);
        ClickControl(JsonButton(1, 2));
        JsonEditor.Text = "[1]";
        ApplyJson();
        Assert.False(Tab.HasError);
        Press(PhysicalKey.S, Ctrl);
        await Saved();
        Assert.Equal(2, Assert.Single(_provider.Saves).Rows.Count);
    }, editable: true);

    private Button DateButton(int row) => Cell(row, 6).Children.OfType<Button>().Single();

    private Calendar? Picker => _window.GetVisualDescendants().OfType<Calendar>().SingleOrDefault(c => c.IsEffectivelyVisible);

    private Task WithTimestamps(Func<Task> test)
    {
        _provider.Columns["items"] =
        [
            new("id", IsNullable: false, HasDefault: false, IsReadOnly: false),
            new("recorded", IsNullable: true, HasDefault: true, IsReadOnly: false),
            new("scheduled", IsNullable: true, HasDefault: false, IsReadOnly: false),
        ];
        _provider.Execute = (_, _) => new QueryEvent[]
        {
            new ResultSetStarted([
                new("id", "integer", typeof(int)),
                new("recorded", "timestamp with time zone", typeof(DateTime)),
                new("scheduled", "timestamp without time zone", typeof(DateTime)),
            ]),
            new RowBatch([
                [1, new DateTime(2026, 12, 28, 23, 58, 59, DateTimeKind.Utc).AddTicks(1234560), new DateTime(2028, 2, 29, 1, 2, 3)],
                [2, null, null],
            ]),
            new StatementCompleted(0, TimeSpan.Zero),
        }.ToAsyncEnumerable();
        return WithTable(test);
    }

    private TimestampPicker Timestamp => _window.GetVisualDescendants().OfType<TimestampPicker>().Single(c => c.IsEffectivelyVisible);

    private void OpenTimestamp(int row, int column) => ClickControl(Cell(row, column).Children.OfType<Button>().Single());

    [Fact]
    public Task Timestamp_picker_saves_UTC_and_microseconds_after_changing_both_parts() => WithTimestamps(async () =>
    {
        OpenTimestamp(0, 1);
        Assert.Equal(new DateTime(2026, 12, 28), Picker!.SelectedDate);
        var clock = Timestamp.FindControl<TimePicker>("Clock")!;
        Assert.Equal(new TimeSpan(23, 58, 59), clock.SelectedTime);
        ClickControl(Picker.GetVisualDescendants().OfType<CalendarDayButton>().Single(b => b.Content?.ToString() == "14"));
        ClickControl(clock);
        var presenter = _window.GetVisualDescendants().OfType<TimePickerPresenter>().Single();
        var parts = presenter.GetVisualDescendants().OfType<DateTimePickerPanel>().ToDictionary(p => p.PanelType);
        parts[DateTimePickerPanelType.Hour].SelectedValue = 0;
        parts[DateTimePickerPanelType.Minute].SelectedValue = 15;
        parts[DateTimePickerPanelType.Second].SelectedValue = 30;
        ClickControl(presenter.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PART_AcceptButton"));
        Dispatcher.UIThread.RunJobs();
        Assert.False(Tab.HasUnsavedChanges);
        Assert.Equal("2026-12-14 00:15:30.123456+00", Timestamp.FindControl<TextBlock>("Preview")!.Text);
        Save("timestamp-picker.png");
        ClickControl(Timestamp.FindControl<Button>("Apply")!);
        Assert.Equal("2026-12-14 00:15:30.123456+00", TextOf(Cell(0, 1)));
        Press(PhysicalKey.S, Ctrl);
        await Saved();
        Assert.Equal(new NewValue("recorded", "2026-12-14 00:15:30.123456+00"), OnlySavedValue());
    });

    [Theory]
    [InlineData("+05:45")]
    [InlineData("-03:30")]
    [InlineData("Z")]
    [InlineData(" America/New_York")]
    public Task Timestamp_picker_keeps_a_typed_zone_without_converting_the_clock(string zone) => WithTimestamps(() =>
    {
        Tab.Data!.Edits!.SetText(Tab.Data.Rows[0], 1, "2028-02-29 15:30:20.012345" + zone);
        Click(0, 1);
        Press(PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        Assert.Equal(new DateTime(2028, 2, 29), Picker!.SelectedDate);
        Picker.SelectedDate = new DateTime(2028, 3, 1);
        ClickControl(Timestamp.FindControl<Button>("Apply")!);
        Assert.Equal("2028-03-01 15:30:20.012345" + zone, TextOf(Cell(0, 1)));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Timestamp_picker_does_not_add_a_zone_or_change_the_row_when_cancelled() => WithTimestamps(() =>
    {
        OpenTimestamp(0, 2);
        Timestamp.FindControl<TimePicker>("Clock")!.SelectedTime = TimeSpan.Zero;
        ClickControl(Timestamp.FindControl<Button>("Cancel")!);
        Assert.False(Tab.HasUnsavedChanges);
        OpenTimestamp(0, 2);
        Assert.Equal(new TimeSpan(1, 2, 3), Timestamp.FindControl<TimePicker>("Clock")!.SelectedTime);
        Timestamp.FindControl<TimePicker>("Clock")!.SelectedTime = TimeSpan.Zero;
        ClickControl(Timestamp.FindControl<Button>("Apply")!);
        Assert.Equal("2028-02-29 00:00:00", TextOf(Cell(0, 2)));
        Tab.DiscardCommand.Execute(null);
        OpenTimestamp(1, 1);
        Assert.Null(Picker!.SelectedDate);
        Assert.False(Timestamp.FindControl<Button>("Apply")!.IsEnabled);
        Picker.SelectedDate = new DateTime(2026, 12, 31);
        ClickControl(Timestamp.FindControl<Button>("Apply")!);
        Assert.Equal("2026-12-31 00:00:00+00", TextOf(Cell(1, 1)));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Picking_a_day_edits_the_date_and_saves_it_in_ISO_format() => WithTable(async () =>
    {
        Assert.False(DateButton(0).IsVisible);
        Assert.Equal("2026-12-28", TextOf(Cell(0, 6)));
        ClickEditMode();
        ClickControl(DateButton(0));
        Assert.Equal(new DateTime(2026, 12, 28), Picker!.SelectedDate);
        Assert.False(Tab.HasUnsavedChanges);
        Save("date-picker.png");
        ClickControl(Picker.GetVisualDescendants().OfType<CalendarDayButton>().Single(b => b.Content?.ToString() == "14"));
        Assert.Null(Picker);
        Assert.Equal("2026-12-14", TextOf(Cell(0, 6)));
        Assert.Contains("edited", Cell(0, 6).Classes);
        Press(PhysicalKey.S, Ctrl);
        await Saved();
        Assert.Equal(new NewValue("due", "2026-12-14"), OnlySavedValue());
    }, editMode: false);

    [Fact]
    public Task Picking_the_original_day_clears_an_edit() => WithTable(() =>
    {
        ClickControl(DateButton(2));
        Press(PhysicalKey.ArrowLeft);
        Press(PhysicalKey.Enter);
        Assert.True(Tab.HasUnsavedChanges);
        ClickControl(DateButton(2));
        Press(PhysicalKey.ArrowRight);
        Press(PhysicalKey.Enter);
        Assert.False(Tab.HasUnsavedChanges);
        Assert.Equal("2028-02-29", TextOf(Cell(2, 6)));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Date_picker_preserves_null_default_and_typed_dates_until_confirmed() => WithTable(() =>
    {
        Click(1, 6);
        Press(PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        Assert.Null(Picker!.SelectedDate);
        Press(PhysicalKey.Escape);
        Assert.Null(Picker);
        Assert.False(Tab.HasUnsavedChanges);

        Click(1, 6, times: 2);
        Type("2028-02-29");
        Press(PhysicalKey.Enter);
        ClickControl(DateButton(1));
        Assert.Equal(new DateTime(2028, 2, 29), Picker!.SelectedDate);
        Press(PhysicalKey.ArrowLeft);
        Press(PhysicalKey.Enter);
        Assert.Null(Picker);
        Assert.Equal("2028-02-28", TextOf(Cell(1, 6)));
        Press(PhysicalKey.Digit0, Ctrl);
        Assert.False(Tab.HasUnsavedChanges);

        var added = Tab.Data!.Edits!.AddRow();
        Dispatcher.UIThread.RunJobs();
        ClickControl(DateButton(3));
        Assert.Null(Picker!.SelectedDate);
        Press(PhysicalKey.Escape);
        Assert.IsType<DefaultValue>(added[6]);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Boolean_cells_toggle_only_in_edit_mode_and_save_like_other_edits() => WithTable(async () =>
    {
        Assert.False(Active(0).IsChecked);
        Assert.True(Active(1).IsChecked);
        Assert.Null(Active(2).IsChecked);
        Assert.Equal("NULL", Active(2).Content);
        ClickActive(0);
        Assert.False(Active(0).IsChecked);
        Assert.False(Tab.HasUnsavedChanges);

        ClickEditMode();
        ClickActive(0);
        Assert.True(Active(0).IsChecked);
        Assert.Contains("edited", Cell(0, 5).Classes);
        Assert.Null(Editor);
        Press(PhysicalKey.Space);
        Assert.False(Active(0).IsChecked);
        Assert.False(Tab.HasUnsavedChanges);

        ClickActive(2);
        Assert.True(Active(2).IsChecked);
        Press(PhysicalKey.Digit0, Ctrl);
        Assert.Null(Active(2).IsChecked);
        Assert.False(Tab.HasUnsavedChanges);

        ClickActive(1);
        Press(PhysicalKey.S, Ctrl);
        await Saved();
        Assert.Equal(new NewValue("active", "False"), OnlySavedValue());
    }, editMode: false);

    [Fact]
    public Task Clicking_a_checkbox_keeps_the_open_text_edit_and_discard_restores_both() => WithTable(() =>
    {
        Click(0, 1, times: 2);
        Type("uno");
        ClickActive(1);
        Assert.Null(Editor);
        Assert.Equal("uno", TextOf(Cell(0, 1)));
        Assert.False(Active(1).IsChecked);

        Tab.DiscardCommand.Execute(null);
        Assert.True(Active(1).IsChecked);
        Assert.Equal("one", TextOf(Cell(0, 1)));
        Assert.False(Tab.HasUnsavedChanges);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Boolean_cells_respect_deletion_and_show_defaults_until_changed() => WithTable(() =>
    {
        Click(0, 5, times: 2);
        Assert.Null(Editor);
        Press(PhysicalKey.Delete);
        ClickActive(0);
        Assert.False(Active(0).IsChecked);
        Assert.False(Tab.Data!.Rows[0].HasEdits);

        var row = Tab.Data.Edits!.AddRow();
        Dispatcher.UIThread.RunJobs();
        Assert.Null(Active(3).IsChecked);
        Assert.Equal("DEFAULT", Active(3).Content);
        ClickActive(3);
        Assert.True(Active(3).IsChecked);
        Assert.Equal(new CellEdit("True"), row.EditOf(5));
        return Task.CompletedTask;
    });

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

    private void Save(string fileName, Window? window = null)
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "screenshots");
        Directory.CreateDirectory(directory);
        Dispatcher.UIThread.RunJobs();
        (window ?? _window).CaptureRenderedFrame()!.Save(Path.Combine(directory, fileName));
    }
}
