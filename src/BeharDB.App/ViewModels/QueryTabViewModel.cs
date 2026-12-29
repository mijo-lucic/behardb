using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Windows.Input;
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

    public QueryTabViewModel(string title, ConnectionProfile profile, ConnectionManager manager)
        : base(title, profile, manager)
    {
        SqlText = "";
        Messages = "";
        StatusText = $"Not connected. Run a statement to connect to {profile.Name}.";
    }

    /// <summary>Rows kept per result set; loading stops there and the statement is cancelled.</summary>
    public int MaxRows { get; set; } = 100_000;

    [ObservableProperty]
    public partial string SqlText { get; set; }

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
            if (Session is null)
            {
                StatusText = $"Connecting to {Profile.Name}…";
            }
            var session = await GetSessionAsync();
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
            await DropSessionAsync();
        }
        finally
        {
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
