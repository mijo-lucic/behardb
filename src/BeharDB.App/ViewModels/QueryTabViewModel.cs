using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Windows.Input;
using BeharDB.App.Services;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BeharDB.App.ViewModels;

/// <summary>
/// One SQL editor tab. Its session is opened on the first run.
/// </summary>
public sealed partial class QueryTabViewModel : TabViewModel
{
    private bool _cancelRequested;

    private readonly SessionNodeViewModel? _connection;
    private SqlCompletionService? _completion;

    /// <summary>The file as last read or written, or null for a query that was never saved.</summary>
    private SqlFile? _file;

    internal QueryTabViewModel(SqlFile file, SessionNodeViewModel connection, ConnectionManager manager)
        : this(file.Name, connection, manager)
    {
        _file = file;
        SqlText = file.Text;
    }

    internal QueryTabViewModel(string title, SessionNodeViewModel connection, ConnectionManager manager)
        : this(title, connection.Profile, manager)
    {
        _connection = connection;
        connection.CatalogChanged += InvalidateCompletion;
    }

    public QueryTabViewModel(string title, ConnectionProfile profile, ConnectionManager manager)
        : base(title, profile, manager)
    {
        SqlText = "";
        Messages = "";
        StatusText = $"Not connected. Run a statement to connect to {profile.Name}.";
    }

    public event Action? CompletionInvalidated;

    // Only borrow an already connected reader. The tree selection may now be on another database.
    public SqlCompletionService? GetCompletionService()
    {
        var metadata = Session is null ? _connection?.CompletionMetadata : Session.Metadata as ICompletionMetadata;
        if (Manager.Providers.Get(Profile.ProviderId).Dialect is not ICompletionDialect dialect) return null;
        if (_completion != null && _completion.HasCatalog != (metadata != null)) InvalidateCompletion();
        return _completion ??= new SqlCompletionService(dialect, metadata);
    }

    internal void InvalidateCompletion()
    {
        CompletionInvalidated?.Invoke();
        _completion?.Dispose();
        _completion = null;
    }

    public override async ValueTask DisposeAsync()
    {
        if (_connection != null) _connection.CatalogChanged -= InvalidateCompletion;
        InvalidateCompletion();
        await base.DisposeAsync();
    }

    /// <summary>Rows kept per result set; loading stops there and the statement is cancelled.</summary>
    public int MaxRows { get; set; } = 100_000;

    [ObservableProperty]
    public partial string SqlText { get; set; }

    partial void OnSqlTextChanged(string value) => UpdateUnsavedChanges();

    /// <summary>The file this script was opened from or saved to, or null.</summary>
    public string? FilePath => _file?.Path;

    public override string? TitleTip => FilePath;

    /// <summary>Set by the main window: asks where to save, with a suggested name, and returns the path or null.</summary>
    public Func<string, Task<string?>>? PickSaveFile { get; set; }

    /// <summary>Only a file has changes to lose: a query that was never saved closes without a question.</summary>
    private void UpdateUnsavedChanges()
    {
        HasUnsavedChanges = _file is { } file && SqlText != file.Text;
        SaveCommand.NotifyCanExecuteChanged();
    }

    private bool CanSave => _file is null ? !string.IsNullOrWhiteSpace(SqlText) : HasUnsavedChanges;

    /// <summary>Writes the script to its file, or to a new one the user picks.</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        string name = Title;
        try
        {
            string? path = FilePath;
            if (_file is null)
            {
                path = PickSaveFile is null ? null : await PickSaveFile(SuggestedFileName());
            }
            else if (_file.HasChangedOnDisk && (Confirm is null
                || !await Confirm($"Another program has changed {name} since you opened it. Overwrite it with your version?")))
            {
                return;
            }
            if (path is null)
            {
                return;
            }

            name = Path.GetFileName(path);
            var before = _file?.Encoding;
            _file = await SqlFile.WriteAsync(path, SqlText, before);
            Title = _file.Name;
            OnPropertyChanged(nameof(FilePath));
            OnPropertyChanged(nameof(TitleTip));
            UpdateUnsavedChanges(); // the user may have typed on while it was written
            StatusText = before is null || before == _file.Encoding
                ? $"Saved {_file.Path}."
                : $"Saved {_file.Path} as UTF-8, because {before.WebName} does not have all of its characters.";
        }
        catch (Exception ex)
        {
            StatusText = $"Could not save {name}: {ex.Message}";
        }
    }

    private string SuggestedFileName() => string.Join("_", Title.Split(Path.GetInvalidFileNameChars())) + ".sql";

    public override async Task<bool> ConfirmCloseAsync() =>
        !HasUnsavedChanges || (Confirm is not null && await Confirm($"Discard the unsaved changes to {Title}?"));

    /// <summary>Set by the view: the text selected in the editor, or empty.</summary>
    public Func<string>? GetSelectedText { get; set; }

    public ObservableCollection<ResultSetViewModel> Results { get; } = [];

    [ObservableProperty]
    public partial ResultSetViewModel? SelectedResult { get; set; }

    [ObservableProperty]
    public partial string Messages { get; set; }

    public override ICommand PrimaryCommand => RunCommand;

    public override ICommand StopCommand => CancelCommand;

    protected override void NotifyCommandsChanged()
    {
        RunCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }

    private bool CanRun => !IsRunning;

    /// <summary>Runs the selected text, or the whole script when nothing is selected.</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RunAsync()
    {
        string selection = GetSelectedText?.Invoke() ?? "";
        string script = string.IsNullOrWhiteSpace(selection) ? SqlText : selection;
        if (string.IsNullOrWhiteSpace(script))
        {
            StatusText = "Nothing to run.";
            return;
        }

        IsRunning = true;
        _cancelRequested = false;
        Results.Clear();
        SelectedResult = null;
        Messages = "";
        var stopwatch = Stopwatch.StartNew();
        bool failed = false;
        bool truncating = false;
        long rowsInStatement = 0;
        ResultSetViewModel? current = null;

        try
        {
            bool firstUse = Session is null;
            if (firstUse)
            {
                StatusText = $"Connecting to {Profile.Name}…";
            }
            var session = await GetSessionAsync();
            if (firstUse) InvalidateCompletion();
            StatusText = "Running…";

            var dialect = Manager.Providers.Get(Profile.ProviderId).Dialect;

            // The provider reads rows on a worker thread; only finished batches cross to the
            // UI thread. The small bounded channel makes the reader wait for the grid.
            var channel = Channel.CreateBounded<ScriptEvent>(8);
            var pump = Task.Run(async () =>
            {
                try
                {
                    await foreach (var item in QueryRunner.RunScriptAsync(session, dialect, script))
                    {
                        await channel.Writer.WriteAsync(item);
                    }
                    channel.Writer.Complete();
                }
                catch (Exception ex)
                {
                    channel.Writer.Complete(ex);
                }
            });

            await foreach (var item in channel.Reader.ReadAllAsync())
            {
                string prefix = $"[{item.Index + 1}] ";
                switch (item.Event)
                {
                    case ResultSetStarted started:
                        current = new ResultSetViewModel($"Result {Results.Count + 1}", started.Columns);
                        Results.Add(current);
                        SelectedResult ??= current;
                        rowsInStatement = 0;
                        break;

                    case RowBatch batch when current is not null && !truncating:
                        if (current.AddRows(batch.Rows, MaxRows))
                        {
                            // Stop the server from sending the rest instead of reading it all.
                            truncating = true;
                            await session.Queries.CancelAsync();
                            Log($"{prefix}Stopped after {MaxRows:N0} rows (row limit). The script was not continued.");
                        }
                        rowsInStatement = current.Rows.Count;
                        break;

                    case StatementCompleted completed:
                        Log(current is not null
                            ? $"{prefix}{rowsInStatement:N0} rows in {completed.Elapsed.TotalMilliseconds:N0} ms"
                            : $"{prefix}{completed.RowsAffected:N0} rows affected in {completed.Elapsed.TotalMilliseconds:N0} ms");
                        current = null;
                        break;

                    case QueryFailed when truncating:
                        break; // the cancellation requested at the row limit

                    case QueryFailed failure:
                        failed = true;
                        string where = failure.Position is { } p ? $" at character {p}" : "";
                        Log($"{prefix}Error{where}: {failure.Message}");
                        break;
                }
            }

            await pump;

            string time = $"{stopwatch.Elapsed.TotalMilliseconds:N0} ms";
            StatusText = failed
                ? (_cancelRequested ? $"Cancelled after {time}." : $"Failed after {time}.")
                : truncating ? $"Stopped at the row limit after {time}."
                : $"Done in {time}.";
        }
        catch (Exception ex)
        {
            // Not a statement error: the connection itself failed. Drop the session so
            // the next run reconnects.
            Log($"Error: {ex.Message}");
            StatusText = "Connection failed.";
            InvalidateCompletion();
            await DropSessionAsync();
        }
        finally
        {
            // A partially successful script can also have changed the catalog.
            if (_connection != null) _connection.InvalidateCatalog();
            else InvalidateCompletion();
            IsRunning = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private async Task CancelAsync()
    {
        if (Session is { } session)
        {
            _cancelRequested = true;
            StatusText = "Cancelling…";
            await session.Queries.CancelAsync();
        }
    }

    private void Log(string line) => Messages = Messages.Length == 0 ? line : Messages + Environment.NewLine + line;
}
