using System;
using System.Threading;
using BeharDB.App.Services;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using BeharDB.App.ViewModels;
using BeharDB.App.Views;
using BeharDB.Core;
using BeharDB.Providers.PostgreSql;
using BeharDB.Storage;

namespace BeharDB.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var settings = CreateSettingsStore();
            var appearance = new AppearanceViewModel(settings, (mode, scheme) => AppTheme.Apply(this, mode, scheme));
            appearance.ApplySaved();
            var manager = CreateConnectionManager();
            // Uninstalling on Windows asks about the saved data; elsewhere a notice says once that it stays.
            var savedData = new SavedDataViewModel(manager, settings, AppPaths.DataDirectory, noticeApplies: !OperatingSystem.IsWindows());
            var main = new MainViewModel(manager, CreateUpdater(), appearance, savedData);
            desktop.MainWindow = new MainWindow { DataContext = main };

            // Look for a new version at start and then every few hours, while BeharDB runs.
            var updates = new CancellationTokenSource();
            desktop.MainWindow.Opened += (_, _) => _ = main.Update.RunPeriodicChecksAsync(UpdateInterval, updates.Token);
            // Close what the tree has left open and unused; see MainViewModel.IdleConnectionLimit.
            desktop.MainWindow.Opened += (_, _) => _ = main.RunIdleSweepsAsync(updates.Token);
            desktop.ShutdownRequested += (_, _) => updates.Cancel();
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Where releases are published; see .github/workflows/release.yml.</summary>
    private const string RepositoryUrl = "https://github.com/mijo-lucic/behardb";

    private static readonly TimeSpan UpdateInterval = TimeSpan.FromHours(4);

    /// <summary>Only an installed BeharDB updates itself; a build run from the source does not.</summary>
    private static IAppUpdater CreateUpdater()
    {
        try
        {
            var updater = new VelopackUpdater(RepositoryUrl);
            return updater.IsInstalled ? updater : new NoAppUpdater();
        }
        catch (Exception)
        {
            return new NoAppUpdater();
        }
    }

    private static IAppSettingsStore CreateSettingsStore()
    {
        try
        {
            return new JsonAppSettingsStore(AppPaths.EnsureDataDirectory());
        }
        catch (Exception)
        {
            return new InMemoryAppSettingsStore();
        }
    }

    /// <summary>Composition root: the only place that names concrete providers and stores.</summary>
    private static ConnectionManager CreateConnectionManager()
    {
        string directory = AppPaths.EnsureDataDirectory();
        return new ConnectionManager(
            new ProviderRegistry([new PostgreSqlProvider()]),
            new JsonConnectionProfileStore(directory),
            SecretStores.ForThisSystem(directory));
    }
}
