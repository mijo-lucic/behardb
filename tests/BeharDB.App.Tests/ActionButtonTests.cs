using Avalonia;
using Avalonia.Automation;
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
using IconPath = Avalonia.Controls.Shapes.Path;

namespace BeharDB.App.Tests;

/// <summary>An icon says less than a word, so each one needs a name for screen readers and a tooltip.</summary>
[Collection("Avalonia")] // one Avalonia application at a time
public class ActionButtonTests
{
    private MainViewModel _main = null!;
    private MainWindow _window = null!;

    private async Task InWindow(Func<Task> test)
    {
        var provider = new FakeDatabaseProvider();
        provider.Tree[""] = [new DbObjectNode(DbObjectKind.Table, "orders", "public")];
        provider.PrimaryKeys["orders"] = ["id"];
        provider.Execute = (statement, _) => FakeTable.Page(statement, 1200);
        var manager = new ConnectionManager(new ProviderRegistry([provider]), new InMemoryProfileStore(), new InMemorySecretStore());
        manager.Save(new ConnectionProfile { Name = "dev", ProviderId = "fake" });

        using var session = HeadlessUnitTestSession.StartNew(typeof(RenderTests));
        await session.Dispatch(async () =>
        {
            _main = new MainViewModel(manager);
            _window = new MainWindow { DataContext = _main };
            _window.Show();
            var connection = _main.Connections[0];
            connection.IsExpanded = true;
            await connection.EnsureLoadedAsync();
            _main.SelectedNode = connection.Children[0];
            Dispatcher.UIThread.RunJobs();
            await test();
            _window.Close();
            return true; // makes Dispatch wait for the async body, so its failures are reported
        }, CancellationToken.None);
    }

    private List<Button> IconButtons()
    {
        Dispatcher.UIThread.RunJobs();
        return _window.GetVisualDescendants().OfType<Button>()
            .Where(b => b.GetVisualDescendants().OfType<IconPath>().Any(p => p.Classes.Contains("icon"))).ToList();
    }

    private Button Action(string title) =>
        IconButtons().Single(b => ToolTip.GetTip(b) is ActionTip tip && tip.Title == title);

    [Fact]
    public Task Every_icon_button_has_a_drawn_icon_a_tooltip_and_a_name() => InWindow(() =>
    {
        // Each tab is checked while it is on screen: a detached button has lost its styles.
        _main.NewQueryCommand.Execute(null);
        var titles = CheckIconButtons();
        Assert.Superset(new HashSet<string> { "New connection", "Help", "Close tab", "Run", "Cancel" }, titles);

        _main.OpenTableDataCommand.Execute(null);
        titles = CheckIconButtons();
        Assert.Superset(new HashSet<string> { "Previous page", "Next page", "Apply filter", "Clear filter" }, titles);

        Assert.IsType<TableDataTabViewModel>(_main.SelectedTab).IsSqlVisible = true;
        titles = CheckIconButtons();
        Assert.Superset(new HashSet<string> { "SQL", "Reset SQL" }, titles);
        return Task.CompletedTask;
    });

    private HashSet<string> CheckIconButtons()
    {
        var buttons = IconButtons();
        foreach (var button in buttons)
        {
            var tip = Assert.IsType<ActionTip>(ToolTip.GetTip(button));
            Assert.NotEmpty(tip.Title);
            Assert.NotEmpty(tip.Details);
            Assert.True(ToolTip.GetShowOnDisabled(button), $"{tip.Title}: no tooltip while disabled");

            string? label = button.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault()?.Text;
            Assert.Equal(tip.Title, label ?? AutomationProperties.GetName(button));

            var icon = button.GetVisualDescendants().OfType<IconPath>().Single();
            Assert.NotNull(icon.Stroke);
            var bounds = icon.Data!.Bounds;
            Assert.True(new Rect(0, 0, 16, 16).Contains(bounds), $"{tip.Title}: {bounds} is outside the 16px grid");
        }
        return buttons.Select(b => ((ActionTip)ToolTip.GetTip(b)!).Title).ToHashSet();
    }

    [Theory]
    [InlineData("light", "New connection")]
    [InlineData("dark", "New connection")]
    [InlineData("light", "Edit connection")] // disabled: a table is selected
    public Task Hovering_shows_the_name_shortcut_and_details(string theme, string title) => InWindow(async () =>
    {
        Application.Current!.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        var button = Action(title);
        var tip = (ActionTip)ToolTip.GetTip(button)!;
        ToolTip.SetShowDelay(button, 0);

        _window.MouseMove(button.TranslatePoint(new Point(14, 14), _window)!.Value);
        Dispatcher.UIThread.RunJobs();

        Assert.True(ToolTip.GetIsOpen(button));
        var texts = _window.GetVisualDescendants().OfType<ToolTip>().Single()
            .GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text);
        Assert.Equal([tip.Title, tip.Keys, tip.Details], texts);

        await Task.Delay(400); // let it fade in, for the picture
        Dispatcher.UIThread.RunJobs();
        string directory = Path.Combine(AppContext.BaseDirectory, "screenshots");
        Directory.CreateDirectory(directory);
        _window.CaptureRenderedFrame()!.Save(Path.Combine(directory, $"tooltip-{title.Replace(' ', '-').ToLowerInvariant()}-{theme}.png"));
    });
}
