using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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

/// <summary>The chevron of a tree row takes a click from a few pixels around its small icon too.</summary>
[Collection(AvaloniaTestCollection.Name)]
public class TreeExpanderTests(AvaloniaTestSession avalonia)
{
    [Fact]
    public Task A_click_beside_the_chevron_expands_the_row_and_nothing_moves() => avalonia.Session.Dispatch(async () =>
    {
        var provider = new FakeDatabaseProvider();
        provider.Tree[""] = [new DbObjectNode(DbObjectKind.Schema, "public", HasChildren: true)];
        var manager = new ConnectionManager(new ProviderRegistry([provider]), new InMemoryProfileStore(), new InMemorySecretStore());
        manager.Save(new ConnectionProfile { Name = "dev", ProviderId = "fake" });
        var main = new MainViewModel(manager);
        var window = new MainWindow { DataContext = main };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var row = window.GetVisualDescendants().OfType<TreeViewItem>().First();
        var chevron = row.GetVisualDescendants().OfType<ToggleButton>().Single(t => t.Name == "PART_ExpandCollapseChevron");
        var icon = chevron.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single();
        var container = (Control)chevron.GetVisualParent()!;

        // The icon keeps the theme's 8 px room and place: the container is as wide as before.
        Assert.Equal(8, container.Bounds.Width);
        Assert.True(new Rect(6, 6, 8, 8).Contains(icon.Bounds), $"icon at {icon.Bounds}");
        Assert.True(chevron.Bounds.Width >= 20 && chevron.Bounds.Height >= 20);

        // 5 px left of the icon and 5 px below it, where the icon alone would not take the click.
        var iconTopLeft = icon.TranslatePoint(default, window)!.Value;
        var beside = iconTopLeft + new Point(-5, icon.Bounds.Height + 5);
        window.MouseDown(beside, MouseButton.Left);
        window.MouseUp(beside, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        var connection = (ConnectionNodeViewModel)main.Connections[0];
        Assert.True(connection.IsExpanded);
        await connection.EnsureLoadedAsync();
        Assert.Equal("public", Assert.Single(connection.Children).Title);
        window.Close();
        return true;
    }, CancellationToken.None);
}
