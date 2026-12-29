using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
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

/// <summary>A saved connection. Expanding it connects and lists the top-level objects.</summary>
public sealed partial class ConnectionNodeViewModel : TreeNodeViewModel
{
    private readonly ConnectionManager _manager;
    private readonly Action<string> _status;
    private IDbSession? _session;

    public ConnectionNodeViewModel(ConnectionProfile profile, ConnectionManager manager, Action<string> status)
        : base(profile.Name, "DB", expandable: true)
    {
        Profile = profile;
        _manager = manager;
        _status = status;
    }

    public ConnectionProfile Profile { get; }

    public bool IsConnected => _session is not null;

    protected override async Task<IReadOnlyList<TreeNodeViewModel>> LoadChildrenAsync()
    {
        if (_session is null)
        {
            _status($"Connecting to {Profile.Name}…");
            _session = await _manager.OpenSessionAsync(Profile);
            _status($"Connected to {Profile.Name}.");
        }

        var metadata = _session.Metadata;
        var nodes = await metadata.GetChildrenAsync(null);
        return nodes.Select(TreeNodeViewModel (n) => new ObjectNodeViewModel(n, metadata, _status)).ToList();
    }

    protected override void OnLoadFailed(Exception ex) => _status($"{Profile.Name}: {ex.Message}");

    public async Task DisconnectAsync()
    {
        IsExpanded = false;
        if (_session is { } session)
        {
            _session = null;
            await session.DisposeAsync();
            _status($"Disconnected from {Profile.Name}.");
        }
        ResetChildren();
    }
}

/// <summary>A database object such as a schema or table.</summary>
public sealed class ObjectNodeViewModel : TreeNodeViewModel
{
    private readonly IMetadataReader _metadata;
    private readonly Action<string> _status;

    public ObjectNodeViewModel(DbObjectNode node, IMetadataReader metadata, Action<string> status)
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
        var nodes = await _metadata.GetChildrenAsync(Node);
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
