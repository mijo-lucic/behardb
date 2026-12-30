using System.Windows.Input;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using CommunityToolkit.Mvvm.Input;

namespace BeharDB.App.ViewModels;

/// <summary>The home page as a tab, for when other tabs are open. It has no connection and never opens a session.</summary>
public sealed class HomeTabViewModel(MainViewModel main, ConnectionManager manager) : TabViewModel("Home", NoConnection, manager)
{
    private static readonly ConnectionProfile NoConnection = new() { Name = "", ProviderId = "" };

    /// <summary>The page shows the actions of the main window.</summary>
    public MainViewModel Main { get; } = main;

    public override ICommand PrimaryCommand { get; } = new RelayCommand(() => { }, () => false);

    public override ICommand StopCommand => PrimaryCommand;

    protected override void NotifyCommandsChanged()
    {
    }
}
