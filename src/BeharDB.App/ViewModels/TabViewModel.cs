using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using BeharDB.App.Services;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BeharDB.App.ViewModels;

/// <summary>
/// A tab of the main window. It owns its own database session, opened on first use,
/// so long work here never blocks another tab or the object tree.
/// </summary>
public abstract partial class TabViewModel : ViewModelBase, IAsyncDisposable
{
    private bool _disposed;

    protected TabViewModel(string title, ConnectionProfile profile, ConnectionManager manager)
    {
        Title = title;
        Profile = profile;
        Manager = manager;
        StatusText = "";
    }

    [ObservableProperty]
    public partial string Title { get; protected set; }

    /// <summary>What the title is short for, or null when it says it all.</summary>
    public virtual string? TitleTip => null;

    public ConnectionProfile Profile { get; }

    /// <summary>The connection, its database when the connection lists them all, and whether it is read-only.</summary>
    public string ConnectionName =>
        (Profile.ShowAllDatabases ? $"{Profile.Name} · {Profile.Database}" : Profile.Name) + (Profile.ReadOnly ? " · read-only" : "");

    /// <summary>The environment of the connection, which marks the tab.</summary>
    public ConnectionEnvironment ConnectionEnvironment => ConnectionEnvironment.Find(Profile.Environment);

    protected ConnectionManager Manager { get; }

    /// <summary>The open session, or null before the first use and after a connection failure.</summary>
    protected IDbSession? Session { get; private set; }

    [ObservableProperty]
    public partial string StatusText { get; set; }

    [ObservableProperty]
    public partial bool IsRunning { get; set; }

    partial void OnIsRunningChanged(bool value) => NotifyCommandsChanged();

    /// <summary>True while closing the tab would lose something the user typed.</summary>
    [ObservableProperty]
    public partial bool HasUnsavedChanges { get; set; }

    /// <summary>Set by the main window: asks a yes/no question.</summary>
    public Func<string, Task<bool>>? Confirm { get; set; }

    /// <summary>Asks before unsaved changes are lost. Returns true when the tab may close.</summary>
    public virtual Task<bool> ConfirmCloseAsync() => Task.FromResult(true);

    /// <summary>What F5 does in this tab.</summary>
    public abstract ICommand PrimaryCommand { get; }

    /// <summary>What Escape does in this tab.</summary>
    public abstract ICommand StopCommand { get; }

    /// <summary>Called when <see cref="IsRunning"/> changes: re-evaluate the commands that depend on it.</summary>
    protected abstract void NotifyCommandsChanged();

    public event Action<TabViewModel>? CloseRequested;

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this);

    protected async Task<IDbSession> GetSessionAsync(CancellationToken ct = default)
    {
        if (Session is null)
        {
            var session = await Manager.OpenSessionAsync(Profile, ct);
            if (_disposed)
            {
                // The tab was closed while connecting; nobody else would close this session.
                await session.DisposeAsync();
                throw new OperationCanceledException("The tab was closed.");
            }
            Session = session;
        }
        return Session;
    }

    public virtual async ValueTask DisposeAsync()
    {
        _disposed = true;
        if (IsRunning && Session is { } session)
        {
            try
            {
                await session.Queries.CancelAsync();
            }
            catch
            {
                // Closing anyway.
            }
        }
        await DropSessionAsync();
    }

    protected async Task DropSessionAsync()
    {
        if (Session is { } session)
        {
            Session = null;
            try
            {
                await session.DisposeAsync();
            }
            catch
            {
                // A broken connection may fail to close cleanly; there is nothing to recover.
            }
        }
    }
}
