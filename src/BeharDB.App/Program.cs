using Avalonia;
using System;
using BeharDB.App.Services;
using Velopack;

namespace BeharDB.App;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        // First of all: the installer and updater start BeharDB with their own arguments, which this handles
        // and then exits. It also installs an update that was downloaded but not yet installed.
        var velopack = VelopackApp.Build();
        if (OperatingSystem.IsWindows())
        {
            // Only Windows has an uninstaller that runs BeharDB: ask there what to do with the saved connections.
            velopack.OnBeforeUninstallFastCallback(UninstallCleanup.AskAboutSavedData);
        }
        velopack.Run();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
