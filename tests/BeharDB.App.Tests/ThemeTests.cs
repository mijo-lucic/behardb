using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using BeharDB.App.Services;
using BeharDB.App.ViewModels;
using BeharDB.App.Views;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using BeharDB.Providers.ContractTests;
using BeharDB.Storage;

namespace BeharDB.App.Tests;

/// <summary>Light, dark or as the system is set, and a colour scheme that works in both.</summary>
[Collection(AvaloniaTestCollection.Name)]
public class ThemeTests(AvaloniaTestSession avalonia)
{
    private static readonly string OutputDirectory = Path.Combine(AppContext.BaseDirectory, "screenshots");

    private static Color ColorOf(string key, ThemeVariant variant)
    {
        Assert.True(Application.Current!.TryGetResource(key, variant, out var value), $"no resource {key}");
        return value switch
        {
            ISolidColorBrush brush => brush.Color,
            Color color => color,
            _ => throw new InvalidOperationException($"{key} is a {value?.GetType().Name}"),
        };
    }

    /// <summary>Puts the app back as the other tests expect it: Behar, light.</summary>
    private static void Reset() => AppTheme.Apply(Application.Current!, ThemeModes.Light, ColorSchemes.Default);

    [Fact]
    public Task Every_scheme_gives_its_colours_to_the_app_and_to_Fluent_in_both_themes() => avalonia.Session.Dispatch(() =>
    {
        var app = Application.Current!;
        try
        {
            Assert.Equal(["behar", "ocean", "rose", "forest", "slate"], ColorSchemes.All.Select(s => s.Id));
            var fills = new HashSet<Color>();
            foreach (var scheme in ColorSchemes.All)
            {
                AppTheme.Apply(app, ThemeModes.Dark, scheme);
                Assert.Equal(ThemeVariant.Dark, app.RequestedThemeVariant);

                foreach (var (variant, fluent) in new[] { (ThemeVariant.Light, scheme.Light), (ThemeVariant.Dark, scheme.Dark) })
                {
                    Assert.Equal(fluent.Region, ColorOf("BeharSurfaceAppBrush", variant));
                    Assert.Equal(fluent.Accent, ColorOf("SystemAccentColor", variant));
                    Assert.Equal(fluent.Region, ColorOf("SystemRegionColor", variant));
                }
                Assert.Equal(scheme.Light.Accent, ColorOf("BeharAccentBrush", ThemeVariant.Light));
                // Fluent derives its accent fills from the accent, so a scheme changes them too.
                Assert.True(fills.Add(ColorOf("AccentFillColorDefaultBrush", ThemeVariant.Light)), $"{scheme.Name} kept the fill of another scheme");
            }

            AppTheme.Apply(app, ThemeModes.System, ColorSchemes.Find("ocean"));
            Assert.Equal(ThemeVariant.Default, app.RequestedThemeVariant);
        }
        finally
        {
            Reset();
        }
        Assert.Equal(Color.Parse("#A93859"), ColorOf("BeharAccentBrush", ThemeVariant.Light));
        Assert.Equal(Color.Parse("#FBF7F8"), ColorOf("SystemRegionColor", ThemeVariant.Light));
        return true;
    }, CancellationToken.None);

    [Fact]
    public void A_choice_is_kept_and_an_unknown_one_falls_back_to_the_defaults()
    {
        var store = new InMemoryAppSettingsStore(new AppSettings("sepia", "neon"));
        var applied = new List<(string Mode, string Scheme)>();
        var appearance = new AppearanceViewModel(store, (mode, scheme) => applied.Add((mode, scheme.Id)));

        Assert.Equal(["Follow system", "Light", "Dark", "-", "Behar", "Ocean", "Rose", "Forest", "Slate"],
            appearance.Items.Select(i => i.Header));
        Assert.Equal(["Follow system", "Behar"], appearance.Items.Where(i => i.IsChecked).Select(i => i.Header));

        appearance.Items.Single(i => i.Header == "Dark").SelectCommand.Execute(null);
        appearance.Items.Single(i => i.Header == "Rose").SelectCommand.Execute(null);

        Assert.Equal(["Dark", "Rose"], appearance.Items.Where(i => i.IsChecked).Select(i => i.Header));
        Assert.Equal(new AppSettings("dark", "rose"), store.Load());
        Assert.Equal(("dark", "rose"), applied[^1]);

        // The next start applies the same.
        applied.Clear();
        new AppearanceViewModel(store, (mode, scheme) => applied.Add((mode, scheme.Id))).ApplySaved();
        Assert.Equal([("dark", "rose")], applied);
    }

    [Fact]
    public Task The_theme_button_opens_a_menu_that_changes_the_window_at_once() => avalonia.Session.Dispatch(() =>
    {
        var app = Application.Current!;
        var store = new InMemoryAppSettingsStore();
        var appearance = new AppearanceViewModel(store, (mode, scheme) => AppTheme.Apply(app, mode, scheme));
        var manager = new ConnectionManager(new ProviderRegistry([new FakeDatabaseProvider()]), new InMemoryProfileStore(), new InMemorySecretStore());
        var window = new MainWindow { DataContext = new MainViewModel(manager, appearance: appearance), Width = 1000, Height = 640 };
        try
        {
            appearance.ApplySaved();
            app.RequestedThemeVariant = ThemeVariant.Light;
            window.Show();
            var before = Ground(window);
            Assert.Equal(Color.Parse("#FBF7F8"), before);

            var button = window.GetVisualDescendants().OfType<Button>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Theme");
            Click(button);
            var flyout = Assert.IsType<MenuFlyout>(button.Flyout);
            Assert.True(flyout.IsOpen);
            var presenter = Assert.IsType<MenuFlyoutPresenter>(PopupOf(flyout).Child);
            var items = presenter.GetRealizedContainers().OfType<MenuItem>().ToList();
            Assert.Equal(9, items.Count);
            Assert.Equal("-", items[3].Header);
            Assert.All(items.Where(i => !Equals(i.Header, "-")), i => Assert.Equal(MenuItemToggleType.Radio, i.ToggleType));

            Click(items.Single(i => Equals(i.Header, "Ocean")));
            Assert.False(flyout.IsOpen);
            Assert.Equal(Color.Parse("#F6F8FB"), Ground(window));
            Click(button);
            items = presenter.GetRealizedContainers().OfType<MenuItem>().ToList();
            // A colour and a theme mode are checked side by side.
            Assert.Equal(["Follow system", "Ocean"], items.Where(i => i.IsChecked).Select(i => (string)i.Header!));
            flyout.Hide();

            Click(button);
            Click(presenter.GetRealizedContainers().OfType<MenuItem>().Single(i => Equals(i.Header, "Dark")));
            Assert.Equal(ThemeVariant.Dark, app.RequestedThemeVariant);
            Assert.Equal(Color.Parse("#14181E"), Ground(window));
            Assert.Equal(new AppSettings("dark", "ocean"), store.Load());
            Click(button);
            Assert.Equal(["Dark", "Ocean"],
                presenter.GetRealizedContainers().OfType<MenuItem>().Where(i => i.IsChecked).Select(i => (string)i.Header!));
            Assert.Equal(["Dark", "Ocean"], appearance.Items.Where(i => i.IsChecked).Select(i => i.Header));
            flyout.Hide();
        }
        finally
        {
            window.Close();
            Reset();
        }
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task Every_scheme_renders_in_both_themes() => avalonia.Session.Dispatch(async () =>
    {
        Directory.CreateDirectory(OutputDirectory);
        var app = Application.Current!;
        var provider = new FakeDatabaseProvider();
        provider.Tree[""] = [new DbObjectNode(DbObjectKind.Schema, "public", HasChildren: true)];
        provider.Tree["public"] =
        [
            new DbObjectNode(DbObjectKind.Table, "customers", "public"),
            new DbObjectNode(DbObjectKind.Table, "orders", "public"),
        ];
        var manager = new ConnectionManager(new ProviderRegistry([provider]), new InMemoryProfileStore(), new InMemorySecretStore());
        manager.Save(new ConnectionProfile { Name = "Orders (dev)", ProviderId = "fake" });
        try
        {
            foreach (var scheme in ColorSchemes.All)
            {
                foreach (var mode in new[] { ThemeModes.Light, ThemeModes.Dark })
                {
                    AppTheme.Apply(app, mode, scheme);
                    var main = new MainViewModel(manager);
                    var connection = (ConnectionNodeViewModel)main.Connections[0];
                    connection.IsExpanded = true;
                    await connection.EnsureLoadedAsync();
                    var schema = connection.Children[0];
                    schema.IsExpanded = true;
                    await schema.EnsureLoadedAsync();
                    main.SelectedNode = schema.Children[1];
                    main.NewQueryCommand.Execute(null);
                    ((QueryTabViewModel)main.SelectedTab!).SqlText = "select id, customer, total\nfrom public.orders\nwhere total > 100;";

                    var window = new MainWindow { DataContext = main, Width = 1000, Height = 640 };
                    window.Show();
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(mode == ThemeModes.Light ? scheme.Light.Region : scheme.Dark.Region, Ground(window));
                    window.CaptureRenderedFrame()!.Save(Path.Combine(OutputDirectory, $"theme-{scheme.Id}-{mode}.png"));
                    window.Close();
                }
            }
        }
        finally
        {
            Reset();
        }
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task Selected_SQL_is_readable_in_every_scheme() => avalonia.Session.Dispatch(() =>
    {
        Directory.CreateDirectory(OutputDirectory);
        var manager = new ConnectionManager(new ProviderRegistry([new FakeDatabaseProvider()]), new InMemoryProfileStore(), new InMemorySecretStore());
        manager.Save(new ConnectionProfile { Name = "dev", ProviderId = "fake" });
        var main = new MainViewModel(manager);
        main.SelectedNode = main.Connections[0];
        main.NewQueryCommand.Execute(null);
        ((QueryTabViewModel)main.SelectedTab!).SqlText =
            "-- the highest code\nselect max(code) as max_all, 'text', 12.5\nfrom shop.customer_groups\nwhere not is_deleted;\n\nselect 1; -- not selected";
        var window = new MainWindow { DataContext = main, Width = 1000, Height = 640 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var editor = window.GetVisualDescendants().OfType<TextEditor>().Single();
            editor.Select(0, editor.Text.IndexOf("\n\n", StringComparison.Ordinal));

            // The colours of keywords, functions, strings, numbers and comments in the editor's light and dark themes.
            string[] light = ["#0000FF", "#795E26", "#A31515", "#098658", "#008000"];
            string[] dark = ["#569CD6", "#DCDCAA", "#CE9178", "#B5CEA8", "#6A9955"];
            foreach (var scheme in ColorSchemes.All)
            {
                foreach (var (mode, syntax) in new[] { (ThemeModes.Light, light), (ThemeModes.Dark, dark) })
                {
                    AppTheme.Apply(Application.Current!, mode, scheme); // while the editor is open
                    Dispatcher.UIThread.RunJobs();
                    var ground = Assert.IsAssignableFrom<ISolidColorBrush>(editor.TextArea.SelectionBrush).Color;
                    Assert.Equal(ColorOf("BeharAccentSubtleBrush", ThemeModes.ToVariant(mode)), ground);
                    Assert.Null(editor.TextArea.SelectionForeground);
                    Assert.All(syntax, c => Assert.True(Contrast(Color.Parse(c), ground) >= 3, $"{c} on {ground} in {scheme.Name} {mode}"));
                    window.CaptureRenderedFrame()!.Save(
                        Path.Combine(OutputDirectory, $"selection-{scheme.Id}-{mode}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                }
            }
        }
        finally
        {
            window.Close();
            Reset();
        }
        return true;
    }, CancellationToken.None);

    /// <summary>The WCAG contrast ratio, as in design/palette.mjs.</summary>
    private static double Contrast(Color a, Color b)
    {
        static double Channel(byte value)
        {
            double c = value / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        static double Luminance(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    /// <summary>The colour of the window's own ground, as it is drawn.</summary>
    private static Color Ground(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        var brush = Assert.IsAssignableFrom<ISolidColorBrush>(window.Background);
        return brush.Color;
    }

    private static Popup PopupOf(PopupFlyoutBase flyout) =>
        (Popup)typeof(PopupFlyoutBase).GetProperty("Popup", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(flyout)!;

    private static void Click(Control control)
    {
        var root = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }
}
