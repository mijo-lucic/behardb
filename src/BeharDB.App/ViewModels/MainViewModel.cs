using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using BeharDB.App.Services;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BeharDB.App.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private readonly ConnectionManager _manager;

    public MainViewModel(ConnectionManager manager, IAppUpdater? updater = null)
    {
        _manager = manager;
        Update = new UpdateViewModel(updater ?? new NoAppUpdater())
        {
            Status = text => StatusText = text,
            ConfirmRestart = ConfirmExitAsync,
        };
        foreach (var profile in manager.GetProfiles().OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            Connections.Add(CreateNode(profile));
        }
        StatusText = Connections.Count == 0 ? "Create a connection to get started." : "Ready.";
    }

    public ObservableCollection<TreeNodeViewModel> Connections { get; } = [];

    /// <summary>New versions of BeharDB: the banner and the check in the status bar.</summary>
    public UpdateViewModel Update { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EditConnectionCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteConnectionCommand))]
    [NotifyCanExecuteChangedFor(nameof(DisconnectCommand))]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    [NotifyCanExecuteChangedFor(nameof(NewQueryCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenTableDataCommand))]
    [NotifyCanExecuteChangedFor(nameof(BackupCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    public partial TreeNodeViewModel? SelectedNode { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; }

    public ObservableCollection<TabViewModel> Tabs { get; } = [];

    [ObservableProperty]
    public partial TabViewModel? SelectedTab { get; set; }

    public bool HasNoTabs => Tabs.Count == 0;

    private int _tabCounter;

    /// <summary>The connection the selected tree node belongs to.</summary>
    private ConnectionNodeViewModel? ConnectionOfSelection => ConnectionOf(SelectedNode);

    private ConnectionNodeViewModel? ConnectionOf(TreeNodeViewModel? node) =>
        node is null ? null : Connections.OfType<ConnectionNodeViewModel>().FirstOrDefault(c => Contains(c, node));

    private bool CanOpenQuery => ConnectionOfSelection is not null;

    private static bool Contains(TreeNodeViewModel root, TreeNodeViewModel node) =>
        ReferenceEquals(root, node) || root.Children.Any(child => Contains(child, node));

    /// <summary>Opens an editor tab on the connection of the selected tree node.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenQuery))]
    private void NewQuery()
    {
        if (ConnectionOfSelection is not { } connection)
        {
            return;
        }

        var tab = new QueryTabViewModel($"{connection.Profile.Name} {++_tabCounter}", connection.Profile, _manager);
        AddTab(tab);
    }

    /// <summary>
    /// Shows the rows of a table or view: the given tree node, or the selected one when null.
    /// A table that is already open gets its tab selected instead of a second one.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanOpenTableData))]
    private void OpenTableData(TreeNodeViewModel? node)
    {
        if ((node ?? SelectedNode) is not ObjectNodeViewModel { HasRows: true } table || ConnectionOf(table) is not { } connection)
        {
            return;
        }

        // Editing a connection replaces its profile, so a tab of the old settings does not match.
        var open = Tabs.OfType<TableDataTabViewModel>()
            .FirstOrDefault(t => ReferenceEquals(t.Profile, connection.Profile) && t.Table == table.Node);
        if (open is not null)
        {
            SelectedTab = open;
            FocusSelectedTab?.Invoke();
            return;
        }

        var tab = new TableDataTabViewModel(table.Node, connection.Profile, _manager);
        AddTab(tab);
        tab.RefreshCommand.Execute(null);
    }

    private bool CanOpenTableData(TreeNodeViewModel? node) => (node ?? SelectedNode) is ObjectNodeViewModel { HasRows: true };

    private void AddTab(TabViewModel tab)
    {
        tab.CloseRequested += OnTabCloseRequested;
        tab.Confirm = question => Confirm?.Invoke(question) ?? Task.FromResult(false);
        Tabs.Add(tab);
        SelectedTab = tab;
        OnPropertyChanged(nameof(HasNoTabs));
        FocusSelectedTab?.Invoke();
    }

    private async void OnTabCloseRequested(TabViewModel tab)
    {
        if (!await tab.ConfirmCloseAsync() || !Tabs.Contains(tab))
        {
            return;
        }

        tab.CloseRequested -= OnTabCloseRequested;
        int index = Tabs.IndexOf(tab);
        Tabs.Remove(tab);
        if (SelectedTab is null && Tabs.Count > 0)
        {
            SelectedTab = Tabs[Math.Min(index, Tabs.Count - 1)];
        }
        OnPropertyChanged(nameof(HasNoTabs));
        await tab.DisposeAsync();
    }

    /// <summary>True when closing the window would lose unsaved changes.</summary>
    public bool HasUnsavedChanges => Tabs.Any(t => t.HasUnsavedChanges);

    /// <summary>Asks once for all tabs with unsaved changes. Returns true when the window may close.</summary>
    public async Task<bool> ConfirmExitAsync()
    {
        string names = string.Join(", ", Tabs.Where(t => t.HasUnsavedChanges).Select(t => t.Title));
        return names.Length == 0
            || (Confirm is not null && await Confirm($"Close BeharDB and lose the unsaved changes in {names}?"));
    }

    /// <summary>Set by the view: shows the dialog and returns the profile to save, or null.</summary>
    public Func<ConnectionDialogViewModel, Task<ConnectionProfile?>>? ShowConnectionDialog { get; set; }

    /// <summary>Set by the view: moves keyboard focus from the tree into the selected tab.</summary>
    public Action? FocusSelectedTab { get; set; }

    /// <summary>Set by the view: asks a yes/no question.</summary>
    public Func<string, Task<bool>>? Confirm { get; set; }

    private ConnectionNodeViewModel? SelectedConnection => SelectedNode as ConnectionNodeViewModel;

    private bool HasSelectedConnection => SelectedConnection is not null;

    private bool HasSelectedNode => SelectedNode is not null;

    [RelayCommand]
    private async Task NewConnectionAsync()
    {
        if (ShowConnectionDialog is null)
        {
            return;
        }

        var profile = await ShowConnectionDialog(new ConnectionDialogViewModel(_manager));
        if (profile is null)
        {
            return;
        }

        _manager.Save(profile);
        var node = CreateNode(profile);
        Connections.Add(node);
        SelectedNode = node;
        StatusText = $"Saved connection {profile.Name}.";
    }

    [RelayCommand(CanExecute = nameof(HasSelectedConnection))]
    private async Task EditConnectionAsync()
    {
        if (SelectedConnection is not { } node || ShowConnectionDialog is null)
        {
            return;
        }

        var profile = await ShowConnectionDialog(new ConnectionDialogViewModel(_manager, node.Profile));
        if (profile is null)
        {
            return;
        }

        _manager.Save(profile);
        await node.DisconnectAsync();
        var replacement = CreateNode(profile);
        Connections[Connections.IndexOf(node)] = replacement;
        SelectedNode = replacement;
        StatusText = $"Saved connection {profile.Name}.";
    }

    [RelayCommand(CanExecute = nameof(HasSelectedConnection))]
    private async Task DeleteConnectionAsync()
    {
        if (SelectedConnection is not { } node)
        {
            return;
        }
        if (Confirm is not null && !await Confirm($"Delete the connection \"{node.Profile.Name}\"? The database itself is not affected."))
        {
            return;
        }

        await node.DisconnectAsync();
        _manager.Delete(node.Profile);
        Connections.Remove(node);
        StatusText = $"Deleted connection {node.Profile.Name}.";
    }

    [RelayCommand(CanExecute = nameof(HasSelectedConnection))]
    private Task DisconnectAsync() => SelectedConnection?.DisconnectAsync() ?? Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(HasSelectedNode))]
    private Task RefreshAsync() => SelectedNode?.RefreshAsync() ?? Task.CompletedTask;

    /// <summary>Set by the view: shows the backup dialog and returns a line for the status bar, or null.</summary>
    public Func<BackupDialogViewModel, Task<string?>>? ShowBackupDialog { get; set; }

    /// <summary>Set by the view: shows the restore dialog and returns a line for the status bar, or null.</summary>
    public Func<RestoreDialogViewModel, Task<string?>>? ShowRestoreDialog { get; set; }

    private bool CanBackup => ConnectionOfSelection is { } c && _manager.GetBackupProvider(c.Profile) is not null;

    /// <summary>Backs up the database of the selected connection to a file.</summary>
    [RelayCommand(CanExecute = nameof(CanBackup))]
    private async Task BackupAsync()
    {
        if (ConnectionOfSelection is not { } connection || ShowBackupDialog is null)
        {
            return;
        }

        var dialog = new BackupDialogViewModel(_manager, connection.Profile) { Confirm = Confirm };
        if (await ShowBackupDialog(dialog) is { } message)
        {
            StatusText = message;
        }
    }

    /// <summary>Restores a backup file into a database on the server of the selected connection.</summary>
    [RelayCommand(CanExecute = nameof(CanBackup))]
    private async Task RestoreAsync()
    {
        if (ConnectionOfSelection is not { } connection || ShowRestoreDialog is null)
        {
            return;
        }

        var dialog = new RestoreDialogViewModel(_manager, connection.Profile) { Confirm = Confirm };
        if (await ShowRestoreDialog(dialog) is { } message)
        {
            StatusText = message;
            if (connection.IsConnected)
            {
                await connection.RefreshAsync();
            }
        }
    }

    private ConnectionNodeViewModel CreateNode(ConnectionProfile profile) =>
        new(profile, _manager, text => StatusText = text);
}
