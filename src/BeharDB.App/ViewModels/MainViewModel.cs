using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BeharDB.App.Services;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using BeharDB.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BeharDB.App.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private readonly ConnectionManager _manager;

    public MainViewModel(ConnectionManager manager, IAppUpdater? updater = null, AppearanceViewModel? appearance = null,
        SavedDataViewModel? savedData = null)
    {
        _manager = manager;
        Appearance = appearance ?? new AppearanceViewModel(new InMemoryAppSettingsStore(), (_, _) => { });
        updater ??= new NoAppUpdater();
        WhatsNew = ReleaseNotes.For(updater.CurrentVersion);
        Update = new UpdateViewModel(updater)
        {
            Status = text => StatusText = text,
            ConfirmRestart = ConfirmExitAsync,
        };
        SavedData = savedData;
        if (savedData is not null)
        {
            savedData.Confirm = question => Confirm?.Invoke(question) ?? Task.FromResult(false);
            savedData.ConfirmExit = ConfirmExitAsync;
            savedData.Status = text => StatusText = text;
        }
        foreach (var profile in manager.GetProfiles())
        {
            Connections.Add(CreateNode(profile));
        }
        StatusText = Connections.Count == 0 ? "Create a connection to get started." : "Ready.";
    }

    public ObservableCollection<TreeNodeViewModel> Connections { get; } = [];

    /// <summary>Where the saved data is and how to delete it; null where nothing is saved, as in most tests.</summary>
    public SavedDataViewModel? SavedData { get; }

    /// <summary>How long the tree keeps a connection open when nothing uses it.</summary>
    public static readonly TimeSpan IdleConnectionLimit = TimeSpan.FromMinutes(15);

    /// <summary>How often the tree looks for connections it no longer uses.</summary>
    public static readonly TimeSpan IdleSweepInterval = TimeSpan.FromMinutes(1);

    /// <summary>Closes the connections the tree no longer uses, at each interval, until cancelled.</summary>
    public async Task RunIdleSweepsAsync(CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(IdleSweepInterval);
            while (await timer.WaitForNextTickAsync(ct))
            {
                await CloseIdleConnectionsAsync();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// One sweep: closes each session of the tree that has gone unused for <see cref="IdleConnectionLimit"/>.
    /// The tree stays as it is, and what needs a closed session opens it again. Query tabs keep their own.
    /// </summary>
    public async Task CloseIdleConnectionsAsync()
    {
        int sweepsAllowed = (int)(IdleConnectionLimit / IdleSweepInterval);
        var closed = new List<string>();
        foreach (var connection in Connections.OfType<ConnectionNodeViewModel>().ToList())
        {
            foreach (var node in new SessionNodeViewModel[] { connection }.Concat(connection.Databases.ToList()))
            {
                if (await node.CloseIfIdleAsync(sweepsAllowed))
                {
                    closed.Add(node.DisplayName);
                }
            }
        }
        if (closed.Count > 0)
        {
            string what = closed.Count == 1 ? $"the connection to {closed[0]}" : $"{closed.Count} connections";
            StatusText = $"Closed {what}, unused for {IdleConnectionLimit.TotalMinutes:0} minutes. The tree connects again when needed.";
        }
    }

    /// <summary>New versions of BeharDB: the banner and the check in the status bar.</summary>
    public UpdateViewModel Update { get; }

    /// <summary>The news on the home page, the newest version first.</summary>
    public IReadOnlyList<ReleaseNote> WhatsNew { get; }

    /// <summary>The theme menu.</summary>
    public AppearanceViewModel Appearance { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EditConnectionCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteConnectionCommand))]
    [NotifyCanExecuteChangedFor(nameof(MoveConnectionUpCommand))]
    [NotifyCanExecuteChangedFor(nameof(MoveConnectionDownCommand))]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    [NotifyCanExecuteChangedFor(nameof(DisconnectCommand))]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    [NotifyCanExecuteChangedFor(nameof(NewQueryCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenSqlFileCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenTableDataCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenDesignCommand))]
    [NotifyCanExecuteChangedFor(nameof(NewTableCommand))]
    [NotifyCanExecuteChangedFor(nameof(DropTableCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenErDiagramCommand))]
    [NotifyPropertyChangedFor(nameof(CanOpenErDiagram))]
    [NotifyPropertyChangedFor(nameof(CanOpenDesign))]
    [NotifyPropertyChangedFor(nameof(CanDropTable))]
    [NotifyPropertyChangedFor(nameof(CanNewTable))]
    [NotifyCanExecuteChangedFor(nameof(BackupCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteDatabaseCommand))]
    [NotifyCanExecuteChangedFor(nameof(CreateDatabaseCommand))]
    [NotifyPropertyChangedFor(nameof(HasSelectedConnection))]
    [NotifyPropertyChangedFor(nameof(CanConnect))]
    [NotifyPropertyChangedFor(nameof(CanDisconnect))]
    [NotifyPropertyChangedFor(nameof(IsTableSelected))]
    [NotifyPropertyChangedFor(nameof(CanDeleteDatabase))]
    [NotifyPropertyChangedFor(nameof(CanCreateDatabase))]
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

    /// <summary>
    /// The session node for a tree item: that of the database it is in, when its
    /// connection lists every database, or else the connection's own.
    /// </summary>
    private SessionNodeViewModel? SessionOf(TreeNodeViewModel? node)
    {
        if (ConnectionOf(node) is not { } connection)
        {
            return null;
        }
        var database = connection.Databases.FirstOrDefault(d => Contains(d, node!));
        return database ?? (SessionNodeViewModel)connection;
    }

    private static bool Contains(TreeNodeViewModel root, TreeNodeViewModel node) =>
        ReferenceEquals(root, node) || root.Children.Any(child => Contains(child, node));

    /// <summary>Shows the home page. It is there anyway without tabs; beside other tabs it gets one of its own.</summary>
    [RelayCommand]
    private void OpenHome()
    {
        if (Tabs.OfType<HomeTabViewModel>().FirstOrDefault() is { } home)
        {
            SelectedTab = home;
        }
        else if (!HasNoTabs)
        {
            AddTab(new HomeTabViewModel(this, _manager));
        }
    }

    /// <summary>Opens an editor tab on the connection of the selected tree node.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenQuery))]
    private void NewQuery()
    {
        if (ConnectionOfSelection is not { } connection || SessionOf(SelectedNode) is not { } session)
        {
            return;
        }

        string name = connection.ShowsAllDatabases ? $"{session.Profile.Database}" : connection.Profile.Name;
        var tab = new QueryTabViewModel($"{name} {++_tabCounter}", session, _manager);
        AddTab(tab);
    }

    /// <summary>Set by the view: asks for a SQL file to open, and returns its path or null.</summary>
    public Func<Task<string?>>? PickSqlFile { get; set; }

    /// <summary>Set by the view: asks where to save a script, with a suggested name, and returns the path or null.</summary>
    public Func<string, Task<string?>>? PickSaveSqlFile { get; set; }

    /// <summary>
    /// Opens a SQL file in an editor tab on the connection of the selected tree node, without running it.
    /// A file that is already open there gets its tab selected instead of a second one.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanOpenQuery))]
    private async Task OpenSqlFileAsync()
    {
        // Taken before the question: the file belongs to what was selected when the user asked for it.
        if (SessionOf(SelectedNode) is not { } session || PickSqlFile is null || await PickSqlFile() is not { } path)
        {
            return;
        }

        try
        {
            path = Path.GetFullPath(path);
            var open = Tabs.OfType<QueryTabViewModel>().FirstOrDefault(t =>
                Equals(t.Profile, session.Profile) && string.Equals(t.FilePath, path, StringComparison.OrdinalIgnoreCase));
            if (open is not null)
            {
                SelectedTab = open;
                FocusSelectedTab?.Invoke();
                return;
            }

            var file = await SqlFile.ReadAsync(path);
            AddTab(new QueryTabViewModel(file, session, _manager));
            StatusText = file.IsCodePage
                ? $"Opened {file.Name} as {file.Encoding.WebName}, because it is not UTF-8. Check its special characters."
                : $"Opened {file.Name}.";
        }
        catch (Exception ex)
        {
            StatusText = $"Could not open {Path.GetFileName(path)}: {ex.Message}";
        }
    }

    /// <summary>
    /// Shows the rows of a table or view: the given tree node, or the selected one when null.
    /// A table that is already open gets its tab selected instead of a second one.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanOpenTableData))]
    private void OpenTableData(TreeNodeViewModel? node)
    {
        if ((node ?? SelectedNode) is not ObjectNodeViewModel { HasRows: true } table || SessionOf(table)?.Profile is not { } profile)
        {
            return;
        }

        // Editing a connection replaces its profile, so a tab of the old settings does not match.
        ShowTable(
            t => Equals(t.Profile, profile) && t.Table == table.Node && !t.ShowsLink,
            () => new TableDataTabViewModel(table.Node, profile, _manager));
    }

    /// <summary>
    /// Shows the row that a foreign key refers to, in a tab of its own: the table may be open already with
    /// another filter or unsaved changes. Following the same key again selects the tab it opened.
    /// </summary>
    private void OpenLinkedRow(ConnectionProfile profile, TableLink link) => ShowTable(
        t => Equals(t.Profile, profile) && t.Table == link.Table && t.ShowsFilter(link.Filter),
        () => new TableDataTabViewModel(link.Table, profile, _manager, link.Filter));

    /// <summary>Selects the open tab that matches, or else adds a new one and loads its rows.</summary>
    private void ShowTable(Func<TableDataTabViewModel, bool> matches, Func<TableDataTabViewModel> create)
    {
        if (Tabs.OfType<TableDataTabViewModel>().FirstOrDefault(matches) is { } open)
        {
            SelectedTab = open;
            FocusSelectedTab?.Invoke();
            return;
        }

        var tab = create();
        AddTab(tab);
        tab.RefreshCommand.Execute(null);
    }

    /// <summary>True when the selected tree node is a table or view, whose rows can be shown.</summary>
    public bool IsTableSelected => CanOpenTableData(null);

    private bool CanOpenTableData(TreeNodeViewModel? node) => (node ?? SelectedNode) is ObjectNodeViewModel { HasRows: true };

    private void AddTab(TabViewModel tab)
    {
        tab.CloseRequested += OnTabCloseRequested;
        tab.Confirm = question => Confirm?.Invoke(question) ?? Task.FromResult(false);
        if (tab is QueryTabViewModel query)
        {
            query.PickSaveFile = name => PickSaveSqlFile?.Invoke(name) ?? Task.FromResult<string?>(null);
        }
        if (tab is TableDataTabViewModel table)
        {
            table.OpenLink = link => OpenLinkedRow(table.Profile, link);
            table.DesignBusy = () => Tabs.OfType<TableDesignTabViewModel>().Any(design =>
                design.IsApplying && Matches(table, design));
            if (table.Table is { Kind: DbObjectKind.Table, Schema: { } schema } && SupportsDesign(table.Profile))
                table.OpenDesign = () => ShowDesign(table.Profile, schema, table.Table.Name);
        }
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
        if (Tabs.OfType<TableDesignTabViewModel>().Any(t => t.IsApplying))
        {
            StatusText = "Wait for table changes to finish before closing.";
            return false;
        }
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

    /// <summary>Set by the view: asks for a line of text with a prompt, and returns it, or null when cancelled.</summary>
    public Func<string, Task<string?>>? AskText { get; set; }

    private ConnectionNodeViewModel? SelectedConnection => SelectedNode as ConnectionNodeViewModel;

    /// <summary>True when the selected tree node is a connection itself, not something under it.</summary>
    public bool HasSelectedConnection => SelectedConnection is not null;

    /// <summary>True when the selected connection is not connected: the tree's menu then offers Connect.</summary>
    public bool CanConnect => SelectedConnection is { IsConnected: false };

    /// <summary>True when the selected connection is connected: the tree's menu then offers Disconnect.</summary>
    public bool CanDisconnect => SelectedConnection is { IsConnected: true };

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
        // Open tabs keep the settings they were opened with.
        int writable = profile.ReadOnly ? Tabs.Count(t => t.Profile.Id == profile.Id && !t.Profile.ReadOnly) : 0;
        StatusText = $"Saved connection {profile.Name}." +
            (writable == 0 ? "" : $" {writable} tab(s) opened before can still change data: close them to make it read-only everywhere.");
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

    /// <summary>Connects the selected connection and shows what is in it, as expanding it does.</summary>
    [RelayCommand(CanExecute = nameof(HasSelectedConnection))]
    private Task ConnectAsync()
    {
        if (SelectedConnection is not { } node)
        {
            return Task.CompletedTask;
        }
        node.IsExpanded = true;
        // Also when it was expanded already, which is how a failed attempt leaves it.
        return node.EnsureLoadedAsync();
    }

    private bool CanMoveConnectionUp => SelectedConnection is { } node && Connections.IndexOf(node) > 0;

    private bool CanMoveConnectionDown => SelectedConnection is { } node && Connections.IndexOf(node) is var i and >= 0 && i < Connections.Count - 1;

    /// <summary>Moves the selected connection one place up in the tree, and keeps that order.</summary>
    [RelayCommand(CanExecute = nameof(CanMoveConnectionUp))]
    private void MoveConnectionUp() => MoveSelectedConnection(-1);

    /// <summary>Moves the selected connection one place down in the tree, and keeps that order.</summary>
    [RelayCommand(CanExecute = nameof(CanMoveConnectionDown))]
    private void MoveConnectionDown() => MoveSelectedConnection(1);

    private void MoveSelectedConnection(int by)
    {
        if (SelectedConnection is not { } node)
        {
            return;
        }
        int from = Connections.IndexOf(node);
        int to = from + by;
        if (from < 0 || to < 0 || to >= Connections.Count)
        {
            return;
        }

        Connections.Move(from, to);
        SelectedNode = node; // the tree may let go of a moved row
        _manager.SaveOrder(Connections.OfType<ConnectionNodeViewModel>().Select(c => c.Profile.Id).ToList());
        MoveConnectionUpCommand.NotifyCanExecuteChanged();
        MoveConnectionDownCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(HasSelectedConnection))]
    private Task DisconnectAsync() => SelectedConnection?.DisconnectAsync() ?? Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(HasSelectedNode))]
    private Task RefreshAsync()
    {
        SessionOf(SelectedNode)?.InvalidateCatalog();
        return SelectedNode?.RefreshAsync() ?? Task.CompletedTask;
    }

    /// <summary>Set by the view: shows the backup dialog and returns a line for the status bar, or null.</summary>
    public Func<BackupDialogViewModel, Task<string?>>? ShowBackupDialog { get; set; }

    /// <summary>Set by the view: shows the restore dialog and returns a line for the status bar, or null.</summary>
    public Func<RestoreDialogViewModel, Task<string?>>? ShowRestoreDialog { get; set; }

    private bool CanBackup => ConnectionOfSelection is { } c && _manager.GetBackupProvider(c.Profile) is not null;

    /// <summary>Backs up the database of the selected connection to a file.</summary>
    [RelayCommand(CanExecute = nameof(CanBackup))]
    private async Task BackupAsync()
    {
        if (SessionOf(SelectedNode)?.Profile is not { } profile || ShowBackupDialog is null)
        {
            return;
        }

        var dialog = new BackupDialogViewModel(_manager, profile) { Confirm = Confirm };
        _ = dialog.LoadSchemasAsync(); // fills the list while the dialog opens
        if (await ShowBackupDialog(dialog) is { } message)
        {
            StatusText = message;
        }
    }

    private bool CanRestore => CanBackup && ConnectionOfSelection is { Profile.ReadOnly: false };

    /// <summary>Restores a backup file into a database on the server of the selected connection.</summary>
    [RelayCommand(CanExecute = nameof(CanRestore))]
    private async Task RestoreAsync()
    {
        if (ConnectionOfSelection is not { } connection || SessionOf(SelectedNode)?.Profile is not { } profile || ShowRestoreDialog is null)
        {
            return;
        }

        // Into the selected database by default; the connection's own profile carries the server and the password.
        var dialog = new RestoreDialogViewModel(_manager, profile) { Confirm = Confirm };
        string? message = await ShowRestoreDialog(dialog);
        if (message is not null || dialog.ReplacedDatabase) connection.InvalidateCatalog();
        if (connection.IsConnected && (message is not null || dialog.ReplacedDatabase))
        {
            if (connection.ShowsAllDatabases)
            {
                // List again: the database may be new, and the sessions of a replaced one are gone.
                await connection.RefreshAsync();
            }
            else if (dialog.ReplacedDatabase)
            {
                // The database was deleted and created again, which ended the connection to it.
                await connection.ReconnectAsync();
            }
            else
            {
                await connection.RefreshAsync();
            }
        }
        if (message is not null)
        {
            StatusText = message;
        }
    }

    /// <summary>
    /// True when the selected node is in a connection that lists every database, where a new one shows, and that is not read-only.
    /// </summary>
    public bool CanCreateDatabase => ConnectionOfSelection is { ShowsAllDatabases: true, Profile.ReadOnly: false };

    /// <summary>Creates an empty database on the server of the selected connection, and selects it.</summary>
    [RelayCommand(CanExecute = nameof(CanCreateDatabase))]
    private async Task CreateDatabaseAsync()
    {
        if (ConnectionOfSelection is not { ShowsAllDatabases: true } connection || AskText is null)
        {
            return;
        }

        string name = (await AskText($"Name of the new database on {connection.Profile.Host ?? "localhost"}:"))?.Trim() ?? "";
        if (name.Length == 0)
        {
            return;
        }

        StatusText = $"Creating the database {name}…";
        try
        {
            await _manager.CreateDatabaseAsync(connection.Profile, name);
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
            return;
        }

        connection.IsExpanded = true;
        await connection.RefreshAsync();
        SelectedNode = connection.Databases.FirstOrDefault(d => d.Database == name) ?? (TreeNodeViewModel)connection;
        StatusText = $"Created the database {name}.";
    }

    /// <summary>True when the selected tree node is a database of a connection that lists them all and is not read-only.</summary>
    public bool CanDeleteDatabase => SelectedNode is DatabaseNodeViewModel { Profile.ReadOnly: false };

    /// <summary>Deletes the selected database on its server. The connection stays.</summary>
    [RelayCommand(CanExecute = nameof(CanDeleteDatabase))]
    private async Task DeleteDatabaseAsync()
    {
        if (SelectedNode is not DatabaseNodeViewModel database || ConnectionOf(database) is not { } connection)
        {
            return;
        }

        string name = database.Database;
        int openTabs = Tabs.Count(t => Equals(t.Profile, database.Profile));
        string tabs = openTabs == 0 ? "" : $" The {openTabs} tab(s) open on it stop working.";
        if (Confirm is not null && !await Confirm(
                $"Delete the database \"{name}\" on {connection.Profile.Host ?? "localhost"} with everything in it? " +
                $"Whoever is connected to it is disconnected.{tabs} This cannot be undone."))
        {
            return;
        }

        StatusText = $"Deleting the database {name}…";
        try
        {
            await database.CloseAsync();
            await _manager.DropDatabaseAsync(connection.Profile, name);
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
            return;
        }

        await connection.RefreshAsync();
        SelectedNode = connection;
        StatusText = $"Deleted the database {name}.";
    }

    private ConnectionNodeViewModel CreateNode(ConnectionProfile profile)
    {
        var node = new ConnectionNodeViewModel(profile, _manager, text => StatusText = text);
        node.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ConnectionNodeViewModel.IsConnected) && ReferenceEquals(node, SelectedNode))
            {
                OnPropertyChanged(nameof(CanConnect));
                OnPropertyChanged(nameof(CanDisconnect));
            }
        };
        return node;
    }
}
