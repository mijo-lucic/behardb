using Avalonia;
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
using BeharDB.Storage;

namespace BeharDB.App.Tests;

/// <summary>
/// Draws the real windows offscreen with Skia, in both themes, and saves them as PNG files
/// under the test output folder (screenshots/). Nothing appears on the desktop. The tests
/// fail if a view cannot be built or renders blank; the images are for a person to look at.
/// </summary>
[Collection(AvaloniaTestCollection.Name)]
public class RenderTests(AvaloniaTestSession avalonia)
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    private static readonly string OutputDirectory = Path.Combine(AppContext.BaseDirectory, "screenshots");

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public async Task Windows_render_in_both_themes(string theme)
    {
        Directory.CreateDirectory(OutputDirectory);
        await avalonia.Session.Dispatch(async () =>
        {
            Application.Current!.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;

            var provider = new FakeDatabaseProvider();
            provider.Tree[""] =
            [
                new DbObjectNode(DbObjectKind.Schema, "public", HasChildren: true),
                new DbObjectNode(DbObjectKind.Schema, "shop", HasChildren: true),
            ];
            provider.Tree["shop"] =
            [
                new DbObjectNode(DbObjectKind.View, "big_orders", "shop"),
                new DbObjectNode(DbObjectKind.MaterializedView, "order_totals", "shop"),
                new DbObjectNode(DbObjectKind.Table, "orders", "shop"),
            ];
            var manager = new ConnectionManager(new ProviderRegistry([provider]), new InMemoryProfileStore(), new InMemorySecretStore());
            manager.Save(new ConnectionProfile { Name = "Orders (dev)", ProviderId = "fake", Environment = "dev" });
            manager.Save(new ConnectionProfile { Name = "Orders (production)", ProviderId = "fake", Environment = "production", ReadOnly = true });
            manager.Save(new ConnectionProfile { Name = "Reports", ProviderId = "fake", Environment = "local" });
            manager.Save(new ConnectionProfile { Name = "Shop", ProviderId = "fake", Environment = "testing" });
            manager.Save(new ConnectionProfile { Name = "Shop next", ProviderId = "fake", Environment = "staging" });
            manager.Save(new ConnectionProfile { Name = "Unmarked", ProviderId = "fake" });

            // 1. Empty state.
            var main = new MainViewModel(manager);
            var window = new MainWindow { DataContext = main };
            window.Show();
            Save(window, $"main-empty-{theme}.png");

            // 2. Expanded tree, an editor tab and a result.
            var connection = (ConnectionNodeViewModel)main.Connections[0];
            connection.IsExpanded = true;
            await connection.EnsureLoadedAsync();
            var shop = connection.Children[1];
            shop.IsExpanded = true;
            await shop.EnsureLoadedAsync();
            main.SelectedNode = shop.Children[2];
            main.NewQueryCommand.Execute(null);

            var tab = Assert.IsType<QueryTabViewModel>(main.SelectedTab);
            tab.SqlText = "-- recent large orders\nselect id, customer, total, placed_at, note\nfrom shop.orders\nwhere total > 100 and customer like 'customer %'\norder by placed_at desc\nlimit 500;";
            var result = new ResultSetViewModel("Result 1",
            [
                new ColumnInfo("id", "integer", typeof(int)), new ColumnInfo("customer", "text", typeof(string)),
                new ColumnInfo("total", "numeric", typeof(decimal)), new ColumnInfo("placed_at", "timestamptz", typeof(DateTime)),
                new ColumnInfo("note", "text", typeof(string)),
            ]);
            result.AddRows(Enumerable.Range(1, 200).Select(i => new object?[]
            {
                i, $"customer {i}", 100 + i * 3.25m, new DateTime(2026, 12, 28, 9, 0, 0).AddMinutes(-i), i % 3 == 0 ? null : "ok",
            }).ToList(), 1000);
            tab.Results.Add(result);
            tab.SelectedResult = result;
            tab.Messages = "[1] 200 rows in 12 ms";
            tab.StatusText = "Done in 14 ms.";
            Dispatcher.UIThread.RunJobs();
            // On the tree node, the tab and beside the connection name; the unmarked connection has none.
            Assert.Equal(["DEV", "DEV", "Dev", "LOCAL", "PROD", "STAGE", "TEST"], window.GetVisualDescendants().OfType<EnvironmentBadge>()
                .Where(b => b.IsEffectivelyVisible).Select(b => ((TextBlock)b.Child!).Text!).Order(StringComparer.Ordinal));
            Save(window, $"main-query-{theme}.png");

            // 3. Table data, then a failed reload that keeps the rows.
            provider.PrimaryKeys["orders"] = ["id"];
            provider.Execute = (_, _) => new QueryEvent[]
            {
                new ResultSetStarted(result.Columns),
                new RowBatch(result.Rows.Select(r => r.Loaded.ToArray()).ToList()),
                new StatementCompleted(0, TimeSpan.FromMilliseconds(8)),
            }.ToAsyncEnumerable();
            main.OpenTableDataCommand.Execute(null);
            var table = Assert.IsType<TableDataTabViewModel>(main.SelectedTab);
            await table.RefreshCommand.ExecutionTask!;
            await table.SortCommand.ExecuteAsync("placed_at");
            await table.SortCommand.ExecuteAsync("placed_at");
            table.FilterText = "total > 100 and customer like 'customer %'";
            await table.ApplyFilterCommand.ExecuteAsync(null);
            Save(window, $"main-table-{theme}.png");
            provider.Execute = (_, _) => FakeTable.Fail("column \"totl\" does not exist");
            table.FilterText = "totl > 100";
            await table.ApplyFilterCommand.ExecuteAsync(null);
            Save(window, $"main-table-error-{theme}.png");
            window.Close();

            // 3b. The banner of a downloaded update.
            var updated = new MainViewModel(manager, new ReadyUpdater());
            await updated.Update.CheckInBackgroundAsync();
            var updatedWindow = new MainWindow { DataContext = updated };
            updatedWindow.Show();
            Save(updatedWindow, $"main-update-{theme}.png");
            updatedWindow.Close();

            // 3c. A connection that lists every database of its server.
            var allManager = new ConnectionManager(new ProviderRegistry([provider]), new InMemoryProfileStore(), new InMemorySecretStore());
            allManager.Save(new ConnectionProfile { Name = "Local", ProviderId = "fake", Database = "app", ShowAllDatabases = true });
            var all = new MainViewModel(allManager);
            var local = (ConnectionNodeViewModel)all.Connections[0];
            local.IsExpanded = true;
            await local.EnsureLoadedAsync();
            var app = local.Databases.First();
            app.IsExpanded = true;
            await app.EnsureLoadedAsync();
            all.SelectedNode = app;
            var allWindow = new MainWindow { DataContext = all };
            allWindow.Show();
            Save(allWindow, $"main-databases-{theme}.png");
            allWindow.Close();

            // 4. Connection dialog with an error message.
            var dialogViewModel = new ConnectionDialogViewModel(manager) { Name = "Orders (dev)", Port = "abc" };
            dialogViewModel.SaveCommand.Execute(null);
            var dialog = new ConnectionDialog { DataContext = dialogViewModel };
            dialog.Show();
            Save(dialog, $"dialog-{theme}.png");
            var environments = dialog.GetVisualDescendants().OfType<ComboBox>().Last();
            environments.SelectedIndex = 5;
            Assert.Equal("production", dialogViewModel.SelectedEnvironment.Id);
            environments.IsDropDownOpen = true;
            Save(dialog, $"dialog-environment-{theme}.png");
            environments.IsDropDownOpen = false;
            dialog.Close();

            // 5. Backup and restore dialogs, the second with a restore error.
            var profile = manager.GetProfiles()[0] with { Database = "orders" };
            provider.BackupSchemas.Clear();
            provider.BackupSchemas.AddRange([new("orders", true), new("orders_migration", false), new("public", true)]);
            var backupViewModel = new BackupDialogViewModel(manager, profile, new DateTime(2026, 12, 29, 11, 39, 0));
            backupViewModel.LoadSchemasAsync().GetAwaiter().GetResult();
            var backup = new BackupDialog { DataContext = backupViewModel };
            backup.Show();
            Save(backup, $"backup-{theme}.png");
            backup.Close();
            var restoreViewModel = new RestoreDialogViewModel(manager, profile) { FilePath = @"C:\Users\me\dump-orders-202612291139.sql", Database = "orders_local" };
            var restore = new RestoreDialog { DataContext = restoreViewModel };
            restore.Show();
            restoreViewModel.StatusText = "Restored into orders_local with 2 error(s). The first: psql:dump.sql:24: ERROR:  role \"doadmin\" does not exist";
            restoreViewModel.IsError = true;
            Save(restore, $"restore-{theme}.png");
            restore.Close();

            // 6. Help dialog.
            var help = new HelpDialog();
            help.Show();
            Save(help, $"help-{theme}.png");
            help.Close();

            // 7. About dialog, with where the saved data is and the button that deletes it.
            const string dataFolder = "/home/you/.config/BeharDB";
            var about = new AboutDialog { DataContext = new SavedDataViewModel(manager, new InMemoryAppSettingsStore(), dataFolder, noticeApplies: true) };
            about.Show();
            Save(about, $"about-{theme}.png");
            Assert.Contains(about.GetVisualDescendants().OfType<Button>(), b => b.IsEffectivelyVisible && Equals(b.Content, "Delete saved data…"));

            // 8. On macOS and Linux, the notice that removing the app leaves the saved data behind.
            var noticed = new MainViewModel(manager, savedData: new SavedDataViewModel(manager, new InMemoryAppSettingsStore(), dataFolder, noticeApplies: true));
            var noticedWindow = new MainWindow { DataContext = noticed };
            noticedWindow.Show();
            Save(noticedWindow, $"main-notice-{theme}.png");
            Assert.Contains(noticedWindow.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == noticed.SavedData!.NoticeText);
            noticedWindow.Close();
            // The same version as in the status bar.
            Assert.Equal($"Version {new BeharDB.App.Services.NoAppUpdater().CurrentVersion}", about.FindControl<TextBlock>("VersionLabel")!.Text);
            about.Close();
            return true; // makes Dispatch wait for the async body, so its failures are reported
        }, CancellationToken.None);
    }

    [Fact]
    public async Task Short_dialogs_scroll_with_their_action_buttons_visible()
    {
        await avalonia.Session.Dispatch(() =>
        {
            const double availableHeight = 240;
            var manager = new ConnectionManager(new ProviderRegistry([new FakeDatabaseProvider()]), new InMemoryProfileStore(), new InMemorySecretStore());
            var profile = new ConnectionProfile { Name = "Orders", ProviderId = "fake" };
            Window[] dialogs =
            [
                new ConnectionDialog { DataContext = new ConnectionDialogViewModel(manager) },
                new BackupDialog { DataContext = new BackupDialogViewModel(manager, profile) },
                new RestoreDialog { DataContext = new RestoreDialogViewModel(manager, profile) },
                new HelpDialog(),
            ];

            foreach (var dialog in dialogs)
            {
                dialog.MaxHeight = availableHeight;
                dialog.Show();
                try
                {
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(dialog.ClientSize.Height <= availableHeight);
                    var body = dialog.GetVisualDescendants().OfType<ScrollViewer>().First();
                    Assert.True(body.Extent.Height > body.Viewport.Height);

                    foreach (var button in dialog.GetVisualDescendants().OfType<Button>().Where(b => b.IsDefault || b.IsCancel))
                    {
                        var top = button.TranslatePoint(default, dialog)!.Value.Y;
                        Assert.InRange(top, 0, dialog.ClientSize.Height - button.Bounds.Height);
                    }
                }
                finally
                {
                    dialog.Close();
                }
            }
        }, CancellationToken.None);
    }

    private sealed class ReadyUpdater : BeharDB.App.Services.IAppUpdater
    {
        public bool IsInstalled => true;
        public string CurrentVersion => "1.0.0";
        public Task<string?> CheckAsync(CancellationToken ct = default) => Task.FromResult<string?>("1.1.0");
        public Task DownloadAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void ApplyAndRestart() { }
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public async Task Er_diagram_renders_in_both_themes(string theme)
    {
        Directory.CreateDirectory(OutputDirectory);
        await avalonia.Session.Dispatch(async () =>
        {
            Application.Current!.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
            var provider = new FakeDatabaseProvider { Capabilities = ProviderCapabilities.Schemas | ProviderCapabilities.Diagrams };
            provider.Tree[""] = [new DbObjectNode(DbObjectKind.Schema, "shop", HasChildren: true)];
            provider.Diagrams["shop"] = ErDiagramTests.Shop;
            var manager = new ConnectionManager(new ProviderRegistry([provider]), new InMemoryProfileStore(), new InMemorySecretStore());
            manager.Save(new ConnectionProfile { Name = "Shop", ProviderId = "fake", Environment = "dev" });

            var main = new MainViewModel(manager);
            var window = new MainWindow { DataContext = main, Width = 1280, Height = 760 };
            window.Show();
            var connection = (ConnectionNodeViewModel)main.Connections[0];
            connection.IsExpanded = true;
            await connection.EnsureLoadedAsync();
            main.SelectedNode = connection.Children[0];
            main.OpenErDiagramCommand.Execute(null);
            var tab = Assert.IsType<ErDiagramTabViewModel>(main.SelectedTab);
            await tab.ReloadCommand.ExecutionTask!;
            Dispatcher.UIThread.RunJobs();

            var canvas = window.GetVisualDescendants().OfType<ErDiagramCanvas>().Single();
            canvas.FitToView();
            var places = canvas.Places;
            Assert.Equal(6, places.Count); // five tables and the table of another schema
            Assert.True(places["customers"].Right < places["orders"].Left);
            Assert.True(places["orders"].Right < places["order_lines"].Left);
            Assert.True(places["settings"].Top >= places.Where(p => p.Key != "settings").Max(p => p.Value.Bottom));
            Save(window, $"er-diagram-{theme}.png");

            // Reading again keeps where the tables were put.
            var moved = places["settings"];
            await tab.ReloadCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(moved, canvas.Places["settings"]);

            string image = Path.Combine(OutputDirectory, $"er-diagram-image-{theme}.png");
            canvas.SaveImage(image);
            Assert.True(new FileInfo(image).Length > 1000);
        }, CancellationToken.None);
    }

    private static void Save(Window window, string fileName)
    {
        Dispatcher.UIThread.RunJobs();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        Assert.True(frame.PixelSize.Width > 100 && frame.PixelSize.Height > 100, $"{fileName}: {frame.PixelSize}");
        frame.Save(Path.Combine(OutputDirectory, fileName));
    }
}
