using System;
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
            desktop.MainWindow = new MainWindow
            {
                DataContext = new MainViewModel(CreateConnectionManager()),
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Composition root: the only place that names concrete providers and stores.</summary>
    private static ConnectionManager CreateConnectionManager()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("BeharDB stores passwords with Windows DPAPI and runs on Windows only for now.");
        }

        string directory = AppPaths.EnsureDataDirectory();
        return new ConnectionManager(
            new ProviderRegistry([new PostgreSqlProvider()]),
            new JsonConnectionProfileStore(directory),
            new DpapiSecretStore(directory));
    }
}
