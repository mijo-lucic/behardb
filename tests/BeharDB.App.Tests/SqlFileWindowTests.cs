using Avalonia;
using Avalonia.Automation;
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

/// <summary>Opens and saves SQL files with real keys in an offscreen main window.</summary>
[Collection(AvaloniaTestCollection.Name)]
public sealed class SqlFileWindowTests(AvaloniaTestSession avalonia) : IDisposable
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;

    private readonly string _folder = Directory.CreateTempSubdirectory("behardb-sql-").FullName;
    private readonly FakeDatabaseProvider _provider = new();
    private readonly List<string> _questions = [];
    private bool _answer;
    private string _path = "";
    private MainViewModel _main = null!;
    private MainWindow _window = null!;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private async Task InWindow(Func<Task> test, double width = 1100)
    {
        _path = Path.Combine(_folder, "monthly-report.sql");
        File.WriteAllText(_path, "select 1;");
        _provider.Tree[""] = [new DbObjectNode(DbObjectKind.Table, "orders", "public")];
        _provider.PrimaryKeys["orders"] = ["id"];
        _provider.Execute = (statement, _) => FakeTable.Page(statement, 20);
        var manager = new ConnectionManager(new ProviderRegistry([_provider]), new InMemoryProfileStore(), new InMemorySecretStore());
        manager.Save(new ConnectionProfile { Name = "dev", ProviderId = "fake" });

        await avalonia.Session.Dispatch(async () =>
        {
            _main = new MainViewModel(manager);
            _window = new MainWindow { DataContext = _main, Width = width };
            _main.PickSqlFile = () => Task.FromResult<string?>(_path);
            _main.Confirm = question =>
            {
                _questions.Add(question);
                return Task.FromResult(_answer);
            };
            _window.Show();
            _main.SelectedNode = _main.Connections[0];
            Dispatcher.UIThread.RunJobs();
            await test();
            _answer = true;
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

    private async Task PressOpen()
    {
        Press(PhysicalKey.O, Ctrl);
        await (_main.OpenSqlFileCommand.ExecutionTask ?? Task.CompletedTask);
        Dispatcher.UIThread.RunJobs();
    }

    private async Task PressSave(QueryTabViewModel tab)
    {
        Press(PhysicalKey.S, Ctrl);
        await (tab.SaveCommand.ExecutionTask ?? Task.CompletedTask);
        Dispatcher.UIThread.RunJobs();
    }

    private TextEditor Editor => _window.GetVisualDescendants().OfType<TextEditor>().Single();

    private bool ShowsUnsavedDot => _window.GetVisualDescendants().OfType<TextBlock>()
        .Any(t => AutomationProperties.GetName(t) == "Unsaved changes" && t.IsVisible);

    [Fact]
    public Task Ctrl_O_opens_from_the_tree_and_from_an_editor() => InWindow(async () =>
    {
        _window.GetVisualDescendants().OfType<TreeViewItem>().First().Focus();
        await PressOpen();
        Assert.Equal("select 1;", Editor.Text);
        Assert.True(Editor.TextArea.IsFocused);
        Assert.False(ShowsUnsavedDot);

        _path = Path.Combine(_folder, "other.sql");
        File.WriteAllText(_path, "select 2;");
        await PressOpen();
        Assert.Equal("select 2;", Editor.Text);
        Assert.Equal(["monthly-report.sql", "other.sql"], _main.Tabs.Select(t => t.Title));
        Assert.All(_main.Tabs, t => Assert.False(t.HasUnsavedChanges)); // switching tabs is not an edit
        Assert.Empty(_provider.Executed);
    });

    [Fact]
    public Task Typing_marks_the_tab_and_undo_or_Ctrl_S_clears_it() => InWindow(async () =>
    {
        await PressOpen();
        var tab = (QueryTabViewModel)_main.SelectedTab!;

        _window.KeyTextInput("-");
        Dispatcher.UIThread.RunJobs();
        Assert.True(ShowsUnsavedDot);
        Press(PhysicalKey.Z, SystemKeys.Undo);
        Assert.False(ShowsUnsavedDot);

        _window.KeyTextInput("-");
        await PressSave(tab);
        Assert.False(ShowsUnsavedDot);
        Assert.Equal("-select 1;", File.ReadAllText(_path));
        Assert.Equal("-select 1;", Editor.Text);
    });

    [Fact]
    public Task Ctrl_W_asks_before_changes_to_a_file_are_lost() => InWindow(async () =>
    {
        await PressOpen();
        _window.KeyTextInput("-");
        Press(PhysicalKey.W, Ctrl);
        Assert.Single(_main.Tabs);
        Assert.Contains("monthly-report.sql", Assert.Single(_questions));

        _answer = true;
        Press(PhysicalKey.W, Ctrl);
        Assert.Empty(_main.Tabs);
        Assert.Equal("select 1;", File.ReadAllText(_path));
    });

    [Fact]
    public Task Closing_the_window_asks_before_changes_to_a_file_are_lost() => InWindow(async () =>
    {
        await PressOpen();
        _window.KeyTextInput("-");
        _window.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.True(_window.IsVisible);
        Assert.Contains("monthly-report.sql", Assert.Single(_questions));
    });

    [Fact]
    public Task Ctrl_S_in_a_table_does_not_save_the_script_of_another_tab() => InWindow(async () =>
    {
        await PressOpen();
        var tab = (QueryTabViewModel)_main.SelectedTab!;
        _window.KeyTextInput("-");
        await _main.Connections[0].EnsureLoadedAsync();
        _main.OpenTableDataCommand.Execute(_main.Connections[0].Children[0]);
        Dispatcher.UIThread.RunJobs();
        Assert.IsType<TableDataTabViewModel>(_main.SelectedTab);

        await PressSave(tab);
        Assert.Equal("select 1;", File.ReadAllText(_path));

        _main.SelectedTab = tab;
        Dispatcher.UIThread.RunJobs();
        await PressSave(tab);
        Assert.Equal("-select 1;", File.ReadAllText(_path));
    });

    [Theory]
    [InlineData("light", 1100)]
    [InlineData("dark", 1100)]
    [InlineData("light", 640)] // the smallest window
    public Task The_toolbar_has_room_for_the_open_button(string theme, double width) => InWindow(async () =>
    {
        Application.Current!.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        await PressOpen();
        _window.KeyTextInput("-");
        Dispatcher.UIThread.RunJobs();

        Rect Bounds(Func<Button, bool> which)
        {
            var button = _window.GetVisualDescendants().OfType<Button>().Single(which);
            return new Rect(button.TranslatePoint(default, _window)!.Value, button.Bounds.Size);
        }
        var viewData = Bounds(b => ToolTip.GetTip(b) is ActionTip { Title: "View data" });
        var themeButton = Bounds(b => AutomationProperties.GetName(b) == "Theme");
        Assert.True(viewData.Right <= themeButton.Left, $"{viewData} runs into {themeButton}");

        string directory = Path.Combine(AppContext.BaseDirectory, "screenshots");
        Directory.CreateDirectory(directory);
        using var frame = _window.CaptureRenderedFrame()!;
        frame.Save(Path.Combine(directory, $"sql-file-{theme}-{width}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }, width);
}
