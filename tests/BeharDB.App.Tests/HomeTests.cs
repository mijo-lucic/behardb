using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BeharDB.App.Services;
using BeharDB.App.ViewModels;
using BeharDB.App.Views;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using BeharDB.Providers.ContractTests;

namespace BeharDB.App.Tests;

/// <summary>The home page, and the blossom in the toolbar that opens it.</summary>
[Collection(AvaloniaTestCollection.Name)]
public class HomeTests(AvaloniaTestSession avalonia)
{
    private readonly FakeDatabaseProvider _provider = new();
    private MainViewModel _main = null!;
    private MainWindow _window = null!;

    private async Task InWindow(Action test, double width = 1100, bool hasConnection = true)
    {
        var manager = new ConnectionManager(new ProviderRegistry([_provider]), new InMemoryProfileStore(), new InMemorySecretStore());
        if (hasConnection)
        {
            manager.Save(new ConnectionProfile { Name = "dev", ProviderId = "fake" });
        }
        await avalonia.Session.Dispatch(() =>
        {
            _main = new MainViewModel(manager);
            _window = new MainWindow { DataContext = _main, Width = width };
            _window.Show();
            _main.SelectedNode = _main.Connections.FirstOrDefault();
            Dispatcher.UIThread.RunJobs();
            try
            {
                test();
            }
            finally
            {
                _window.Close();
                Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
            }
            return true;
        }, CancellationToken.None);
    }

    private void ClickLogo()
    {
        var logo = _window.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Home");
        var point = logo.TranslatePoint(new Point(14, 14), _window)!.Value;
        _window.MouseMove(point);
        _window.MouseDown(point, MouseButton.Left);
        _window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private void Press(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        _window.KeyPressQwerty(key, modifiers);
        _window.KeyReleaseQwerty(key, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    private HomeView ShownHome => _window.GetVisualDescendants().OfType<HomeView>().Single(h => h.IsEffectivelyVisible);

    private void Save(string fileName)
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "screenshots");
        Directory.CreateDirectory(directory);
        _window.CaptureRenderedFrame()!.Save(Path.Combine(directory, fileName));
    }

    [Fact]
    public Task Without_tabs_the_home_page_is_there_already() => InWindow(() =>
    {
        Assert.NotNull(ShownHome);
        ClickLogo();
        Assert.Empty(_main.Tabs);
        Assert.NotNull(ShownHome);
    });

    [Fact]
    public Task The_logo_opens_one_home_tab_and_leaves_the_others_alone() => InWindow(() =>
    {
        _main.NewQueryCommand.Execute(null);
        var query = Assert.IsType<QueryTabViewModel>(_main.SelectedTab);
        query.SqlText = "select 1";

        ClickLogo();
        var home = Assert.IsType<HomeTabViewModel>(_main.SelectedTab);
        Assert.NotNull(ShownHome);
        Assert.Equal([query, home], _main.Tabs);

        // The keys of a query do nothing here, least of all in the tab behind.
        Press(PhysicalKey.F5);
        Press(PhysicalKey.Escape);
        Assert.Equal(0, _provider.OpenCount);

        _main.SelectedTab = query;
        ClickLogo();
        Assert.Same(home, _main.SelectedTab);
        Assert.Equal(2, _main.Tabs.Count);

        Press(PhysicalKey.W, RawInputModifiers.Control);
        Assert.Equal([query], _main.Tabs);
        Assert.Same(query, _main.SelectedTab);
        Assert.Equal("select 1", query.SqlText);
    });

    [Theory]
    [InlineData("light", 1100)]
    [InlineData("dark", 1100)]
    [InlineData("light", 760)]
    public Task The_news_is_beside_the_guide_or_below_it_in_a_narrow_window(string theme, double width) => InWindow(() =>
    {
        Application.Current!.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        _main.NewQueryCommand.Execute(null);
        ClickLogo();

        var guide = ShownHome.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "Guide");
        var news = ShownHome.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "News");
        if (width > 1000)
        {
            Assert.True(news.Bounds.X >= guide.Bounds.Right);
            Assert.Equal(guide.Bounds.Y, news.Bounds.Y);
        }
        else
        {
            Assert.Equal(guide.Bounds.X, news.Bounds.X);
            Assert.True(news.Bounds.Y >= guide.Bounds.Bottom);
        }
        Save($"home-{theme}-{width}.png");
    }, width);

    [Fact]
    public Task Without_connections_the_first_step_is_the_accent_button() => InWindow(() =>
    {
        Button NewConnection() => ShownHome.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "New connection"));
        Assert.Contains("accent", NewConnection().Classes);
        Save("home-first-start.png");
    }, hasConnection: false);

    [Fact]
    public void News_without_a_number_is_shown_under_the_running_version_once_that_is_newer()
    {
        string newest = ReleaseNotes.All.First(n => n.Version is not null).Version!;
        var next = new Version(Version.Parse(newest).Major + 1, 0, 0).ToString();

        Assert.All(ReleaseNotes.All, n => Assert.NotEmpty(n.Changes));
        Assert.DoesNotContain(ReleaseNotes.For(newest), n => n.Heading == next);
        if (ReleaseNotes.All[0].Version is null)
        {
            Assert.Equal("Next version", ReleaseNotes.For(newest)[0].Heading);
            Assert.Equal(next, ReleaseNotes.For(next)[0].Heading);
        }
        Assert.Equal(ReleaseNotes.All.Count, ReleaseNotes.For("not a version").Count);
    }
}
