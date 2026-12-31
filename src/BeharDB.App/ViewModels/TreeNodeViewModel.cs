using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using BeharDB.App.Services;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BeharDB.App.ViewModels;

/// <summary>
/// A node of the object tree. Expandable nodes load their children the first time
/// they are expanded; until then they hold one placeholder so the expander shows.
/// </summary>
public partial class TreeNodeViewModel : ViewModelBase
{
    private readonly bool _expandable;
    private bool _loaded;
    private Task? _loading;

    public TreeNodeViewModel(string title, string badge = "", bool expandable = false)
    {
        Title = title;
        Badge = badge;
        _expandable = expandable;
        if (expandable)
        {
            Children.Add(new TreeNodeViewModel("Loading…"));
        }
    }

    [ObservableProperty]
    public partial string Title { get; set; }

    /// <summary>Short kind marker shown before the title, for example "T" for a table.</summary>
    public string Badge { get; }

    /// <summary>The environment to mark the node with. Only a connection has one: what is under it belongs to it.</summary>
    public virtual ConnectionEnvironment ConnectionEnvironment => ConnectionEnvironment.None;

    /// <summary>Mark the node as read-only. Like the environment, only on the connection itself.</summary>
    public virtual bool IsReadOnly => false;

    /// <summary>True for a saved connection, which the tree marks with a plug instead of a badge.</summary>
    public virtual bool IsConnection => false;

    /// <summary>True while the node holds a connection to the server: the tree shows its plug or badge in colour.</summary>
    public virtual bool IsOpen => false;

    public ObservableCollection<TreeNodeViewModel> Children { get; } = [];

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    partial void OnIsExpandedChanged(bool value)
    {
        if (value)
        {
            _ = EnsureLoadedAsync();
        }
    }

    public Task EnsureLoadedAsync()
    {
        if (!_expandable || _loaded)
        {
            return Task.CompletedTask;
        }
        // Share a load that is still running; start a new one otherwise.
        if (_loading is not { IsCompleted: false })
        {
            _loading = LoadAsync();
        }
        return _loading;
    }

    public Task RefreshAsync()
    {
        _loaded = false;
        return EnsureLoadedAsync();
    }

    protected virtual Task<IReadOnlyList<TreeNodeViewModel>> LoadChildrenAsync() =>
        Task.FromResult<IReadOnlyList<TreeNodeViewModel>>([]);

    protected virtual void OnLoadFailed(Exception ex)
    {
    }

    protected void ResetChildren()
    {
        _loaded = false;
        Children.Clear();
        Children.Add(new TreeNodeViewModel("Loading…"));
    }

    private async Task LoadAsync()
    {
        try
        {
            var items = await LoadChildrenAsync();
            Children.Clear();
            foreach (var item in items)
            {
                Children.Add(item);
            }
            if (items.Count == 0)
            {
                Children.Add(new TreeNodeViewModel("(empty)"));
            }
            _loaded = true;
        }
        catch (Exception ex)
        {
            // Stay unloaded so that collapsing and expanding again retries.
            Children.Clear();
            Children.Add(new TreeNodeViewModel(ex.Message, "!"));
            OnLoadFailed(ex);
        }
    }
}

/// <summary>
/// A node that opens a session to one database when expanded and lists its top-level objects.
/// A session left unused for a while is closed, and opened again when the tree or a query tab needs it.
/// </summary>
public abstract partial class SessionNodeViewModel : TreeNodeViewModel
{
    private IDbSession? _session;
    private Task<IDbSession>? _opening;
    private int _idleSweeps;
    private bool _closedForIdle;

    protected SessionNodeViewModel(string title, string displayName, string badge, ConnectionProfile profile, ConnectionManager manager, Action<string> status)
        : base(title, badge, expandable: true)
    {
        DisplayName = displayName;
        Profile = profile;
        Manager = manager;
        Status = status;
    }

    /// <summary>The profile to open sessions with: for a database node, the connection's with that database.</summary>
    public ConnectionProfile Profile { get; }

    /// <summary>The name for the status bar.</summary>
    public string DisplayName { get; }

    protected ConnectionManager Manager { get; }

    protected Action<string> Status { get; }

    public virtual bool IsConnected => _session is not null;

    public override bool IsOpen => _session is not null;

    /// <summary>
    /// The catalog for suggestions in a query tab, only while connected. Asked for after the session
    /// was closed for being idle, it connects again in the background for the suggestions that follow.
    /// </summary>
    internal ICompletionMetadata? CompletionMetadata
    {
        get
        {
            if (_session is { } session)
            {
                _idleSweeps = 0;
                return session.Metadata as ICompletionMetadata;
            }
            if (_closedForIdle)
            {
                _ = ReopenForCompletionAsync();
            }
            return null;
        }
    }

    internal event Action? CatalogChanged;
    internal void InvalidateCatalog() => CatalogChanged?.Invoke();

    protected override async Task<IReadOnlyList<TreeNodeViewModel>> LoadChildrenAsync()
    {
        var metadata = await GetMetadataAsync();
        var nodes = await metadata.GetChildrenAsync(null);
        return nodes.Select(TreeNodeViewModel (n) => new ObjectNodeViewModel(n, GetMetadataAsync, Status)).ToList();
    }

    protected override void OnLoadFailed(Exception ex) => Status($"{DisplayName}: {ex.Message}");

    /// <summary>The session's metadata, connecting first when the session is not open.</summary>
    private async Task<IMetadataReader> GetMetadataAsync()
    {
        if (_session is { } session)
        {
            _idleSweeps = 0;
            return session.Metadata;
        }
        // Share a connect that is still running, so two expanding nodes open one session.
        if (_opening is not { IsCompleted: false })
        {
            _opening = OpenAsync();
        }
        return (await _opening).Metadata;
    }

    private async Task<IDbSession> OpenAsync()
    {
        Status($"Connecting to {DisplayName}…");
        var session = await Manager.OpenSessionAsync(Profile);
        _session = session;
        _idleSweeps = 0;
        _closedForIdle = false;
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(IsOpen));
        Status($"Connected to {DisplayName}.");
        return session;
    }

    private async Task ReopenForCompletionAsync()
    {
        try
        {
            await GetMetadataAsync();
        }
        catch (Exception ex)
        {
            // Leave it to the tree: one failure is enough, not one for every key typed.
            _closedForIdle = false;
            Status($"{DisplayName}: {ex.Message}");
        }
    }

    /// <summary>
    /// Counts one more sweep in which the session was not used, and closes it once it has gone unused
    /// for the given number of sweeps. The tree stays as it is: what needs the session opens it again.
    /// Returns true when it closed the session.
    /// </summary>
    internal async Task<bool> CloseIfIdleAsync(int sweepsAllowed)
    {
        if (_session is null || ++_idleSweeps < sweepsAllowed)
        {
            return false;
        }
        _closedForIdle = true;
        await CloseSessionAsync();
        return true;
    }

    /// <summary>Closes the session and collapses the node; expanding it connects again.</summary>
    public async Task DisconnectAsync()
    {
        bool wasConnected = IsConnected;
        IsExpanded = false;
        await CloseAsync();
        if (wasConnected)
        {
            Status($"Disconnected from {DisplayName}.");
        }
        ResetChildren();
    }

    /// <summary>Closes what is open, without a word in the status bar.</summary>
    public virtual Task CloseAsync()
    {
        _closedForIdle = false;
        return CloseSessionAsync();
    }

    private async Task CloseSessionAsync()
    {
        InvalidateCatalog();
        if (_session is { } session)
        {
            _session = null;
            OnPropertyChanged(nameof(IsConnected));
            OnPropertyChanged(nameof(IsOpen));
            await session.DisposeAsync();
        }
    }
}

/// <summary>
/// A saved connection. Expanding it connects and lists the top-level objects of its database or,
/// when the profile asks for it, every database of the server, each opening its own session.
/// </summary>
public sealed partial class ConnectionNodeViewModel : SessionNodeViewModel
{
    private bool _listed;

    public ConnectionNodeViewModel(ConnectionProfile profile, ConnectionManager manager, Action<string> status)
        : base(profile.Name, profile.Name, "", profile, manager, status)
    {
    }

    public override bool IsConnection => true;

    public override ConnectionEnvironment ConnectionEnvironment => ConnectionEnvironment.Find(Profile.Environment);

    public override bool IsReadOnly => Profile.ReadOnly;

    /// <summary>True when the databases of the server are listed under the connection.</summary>
    public bool ShowsAllDatabases => Profile.ShowAllDatabases && Manager.GetDatabaseAdmin(Profile) is not null;

    public override bool IsConnected => ShowsAllDatabases ? _listed : base.IsConnected;

    /// <summary>Listing the databases holds no connection, so with all databases this is whether any of them is open.</summary>
    public override bool IsOpen => ShowsAllDatabases ? Databases.Any(d => d.IsOpen) : base.IsOpen;

    public IEnumerable<DatabaseNodeViewModel> Databases => Children.OfType<DatabaseNodeViewModel>();

    protected override async Task<IReadOnlyList<TreeNodeViewModel>> LoadChildrenAsync()
    {
        if (!ShowsAllDatabases)
        {
            return await base.LoadChildrenAsync();
        }

        // Listing again replaces the database nodes, so close the sessions of the old ones.
        await CloseDatabasesAsync();
        Status($"Connecting to {Profile.Name}…");
        var names = await Manager.ListDatabasesAsync(Profile);
        _listed = true;
        OnPropertyChanged(nameof(IsConnected));
        Status($"Connected to {Profile.Name}.");
        return names.Select(TreeNodeViewModel (name) =>
        {
            var database = new DatabaseNodeViewModel(Profile with { Database = name }, Profile.Name, Manager, Status);
            database.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(IsOpen))
                {
                    OnPropertyChanged(nameof(IsOpen));
                }
            };
            return database;
        }).ToList();
    }

    public override async Task CloseAsync()
    {
        _listed = false;
        OnPropertyChanged(nameof(IsConnected));
        await CloseDatabasesAsync();
        await base.CloseAsync();
    }

    /// <summary>Closes the session and lists the objects again: needed after its database was deleted or replaced.</summary>
    public async Task ReconnectAsync()
    {
        await CloseAsync();
        ResetChildren();
        if (IsExpanded)
        {
            await EnsureLoadedAsync();
        }
        else
        {
            IsExpanded = true;
        }
    }

    private async Task CloseDatabasesAsync()
    {
        foreach (var database in Databases.ToList())
        {
            await database.CloseAsync();
        }
    }
}

/// <summary>One database of a connection that lists every database of its server.</summary>
public sealed partial class DatabaseNodeViewModel : SessionNodeViewModel
{
    public DatabaseNodeViewModel(ConnectionProfile profile, string connectionName, ConnectionManager manager, Action<string> status)
        : base(profile.Database ?? "", $"{profile.Database} on {connectionName}", "DB", profile, manager, status)
    {
    }

    public string Database => Profile.Database ?? "";
}

/// <summary>A database object such as a schema or table.</summary>
public sealed class ObjectNodeViewModel : TreeNodeViewModel
{
    private readonly Func<Task<IMetadataReader>> _metadata;
    private readonly Action<string> _status;

    /// <param name="metadata">Gets the metadata of the node's session, connecting again when it was closed.</param>
    public ObjectNodeViewModel(DbObjectNode node, Func<Task<IMetadataReader>> metadata, Action<string> status)
        : base(node.Name, BadgeFor(node.Kind), node.HasChildren)
    {
        Node = node;
        _metadata = metadata;
        _status = status;
    }

    public DbObjectNode Node { get; }

    /// <summary>True for objects whose rows can be shown.</summary>
    public bool HasRows => Node.Kind is DbObjectKind.Table or DbObjectKind.View or DbObjectKind.MaterializedView;

    protected override async Task<IReadOnlyList<TreeNodeViewModel>> LoadChildrenAsync()
    {
        var nodes = await (await _metadata()).GetChildrenAsync(Node);
        return nodes.Select(TreeNodeViewModel (n) => new ObjectNodeViewModel(n, _metadata, _status)).ToList();
    }

    protected override void OnLoadFailed(Exception ex) => _status($"{Node.Name}: {ex.Message}");

    private static string BadgeFor(DbObjectKind kind) => kind switch
    {
        DbObjectKind.Database => "DB",
        DbObjectKind.Schema => "S",
        DbObjectKind.Table => "T",
        DbObjectKind.View => "V",
        DbObjectKind.MaterializedView => "MV",
        DbObjectKind.Function => "F",
        DbObjectKind.Sequence => "SQ",
        _ => "",
    };
}
