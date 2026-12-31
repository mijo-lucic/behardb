using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BeharDB.App.ViewModels;

/// <summary>
/// The rows of one table or view, one page at a time. The rows of a table with a primary key can be
/// changed once edit mode is turned on; the changes stay here until they are saved, all together.
/// The SQL behind the rows can be shown and edited; the rows then follow it while it is typed.
/// </summary>
public sealed partial class TableDataTabViewModel : TabViewModel
{
    public const int PageSize = 500;

    private IReadOnlyList<string>? _primaryKey;
    private IReadOnlyList<TableColumn> _columns = [];
    private IReadOnlyList<ForeignKey> _foreignKeys = [];
    private readonly string? _linkFilter;
    private bool _isSaving;
    private ResultRow? _invalidJsonRow;
    private CancellationTokenSource _cancel = new();
    private long _offset;
    private RowSource _shown = new(null, null, null);
    private Task _loading = Task.CompletedTask;

    // The last rows shown that were the table's own, to go back to from typed SQL, and the SQL behind them.
    private RowSource _table = new(null, null, null);
    private string _tableSql = "";
    private string _pageStatus = "";
    private bool _isSettingSql;
    private CancellationTokenSource _typing = new();

    /// <summary>Where the rows come from: the table, or SQL typed by the user. Filter and sort apply on top of either.</summary>
    private sealed record RowSource(string? Sql, string? Filter, SortColumn? Sort);

    /// <param name="linkFilter">The condition that finds the row of a foreign key that was followed, or null for all rows.</param>
    public TableDataTabViewModel(DbObjectNode table, ConnectionProfile profile, ConnectionManager manager, string? linkFilter = null)
        : base(table.Name, profile, manager)
    {
        Table = table;
        _linkFilter = linkFilter;
        _shown = _table = new RowSource(null, linkFilter, null);
        ErrorText = "";
        FilterText = linkFilter ?? "";
        ChangesText = "";
        SqlText = "";
    }

    public DbObjectNode Table { get; }

    public string FullName => TableLinks.FullName(Table);

    /// <summary>The filter tells apart the tabs of one table, which all have its name.</summary>
    public override string? TitleTip => _shown.Filter is null ? null : $"{FullName} where {_shown.Filter}";

    /// <summary>Set by the main window: shows the row that a foreign key refers to.</summary>
    public Action<TableLink>? OpenLink { get; set; }

    internal Func<bool>? DesignBusy { get; set; }
    internal Action? OpenDesign { get; set; }
    public bool HasDesigner => OpenDesign != null;

    [RelayCommand]
    private void Design() => OpenDesign?.Invoke();

    private int _structureRevision;

    /// <summary>True when a foreign key of the rows on screen refers to that table.</summary>
    internal bool RefersTo(string schema, string table) =>
        _foreignKeys.Any(k => k.Table.Schema == schema && k.Table.Name == table);

    internal void StructureChanged(string message = "The table design changed. Refresh to reload columns and keys.")
    {
        _structureRevision++;
        _primaryKey = null;
        if (Edits != null) Edits.LockReason = message;
        StatusText = message;
        NotifyEditCommandsChanged();
    }

    /// <summary>True when the rows are those of the table that match exactly this condition.</summary>
    public bool ShowsFilter(string filter) => _shown.Sql is null && _shown.Filter == filter;

    /// <summary>True while the tab shows only the row of the foreign key that opened it, so it does not stand for the whole table.</summary>
    public bool ShowsLink => _linkFilter is not null && ShowsFilter(_linkFilter);

    /// <summary>The page on screen; null until the first page has loaded.</summary>
    [ObservableProperty]
    public partial ResultSetViewModel? Data { get; set; }

    /// <summary>Why the last load or save failed, or empty. The rows and unsaved changes stay on screen.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string ErrorText { get; set; }

    public bool HasError => ErrorText.Length > 0;

    /// <summary>
    /// True after the user turned editing on. A tab starts without it, so that looking at rows cannot
    /// change them by accident. It stays on while paging, refreshing and saving.
    /// </summary>
    [ObservableProperty]
    public partial bool IsEditMode { get; set; }

    partial void OnIsEditModeChanged(bool value) => NotifyEditCommandsChanged();

    /// <summary>How many rows have unsaved changes, in words, or empty.</summary>
    [ObservableProperty]
    public partial string ChangesText { get; set; }

    /// <summary>The condition in the filter box. The rows on screen follow it only once it is applied.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ClearFilterCommand))]
    public partial string FilterText { get; set; }

    /// <summary>True while the SQL behind the rows is on screen.</summary>
    [ObservableProperty]
    public partial bool IsSqlVisible { get; set; }

    /// <summary>
    /// The SQL behind the rows, without the limits of the page. It follows the filter and the sort order
    /// until the user edits it. From then on, the rows follow the SQL.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResetSqlCommand))]
    public partial string SqlText { get; set; }

    /// <summary>How long typing must pause before the SQL runs by itself.</summary>
    public TimeSpan TypingPause { get; set; } = TimeSpan.FromMilliseconds(600);

    /// <summary>The run that the last edit of <see cref="SqlText"/> started, including the pause before it.</summary>
    public Task LiveRun { get; private set; } = Task.CompletedTask;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextPageCommand))]
    public partial bool HasNextPage { get; set; }

    public override ICommand PrimaryCommand => RefreshCommand;

    public override ICommand StopCommand => CancelCommand;

    protected override void NotifyCommandsChanged()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        NextPageCommand.NotifyCanExecuteChanged();
        PreviousPageCommand.NotifyCanExecuteChanged();
        SortCommand.NotifyCanExecuteChanged();
        ApplyFilterCommand.NotifyCanExecuteChanged();
        ClearFilterCommand.NotifyCanExecuteChanged();
        ResetSqlCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        NotifyEditCommandsChanged();
    }

    private void NotifyEditCommandsChanged()
    {
        if (Edits is { } edits)
        {
            edits.IsBusy = IsRunning;
        }
        if (Data is { } data)
        {
            data.IsEditable = IsEditMode && data.Edits is not null;
        }
        ToggleEditModeCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
        DiscardCommand.NotifyCanExecuteChanged();
        AddRowCommand.NotifyCanExecuteChanged();
        DeleteRowsCommand.NotifyCanExecuteChanged();
        SetNullCommand.NotifyCanExecuteChanged();
    }

    private bool CanLoad => !IsRunning;

    private bool CanGoNext => !IsRunning && HasNextPage;

    private bool CanClearFilter => !IsRunning && (!string.IsNullOrEmpty(FilterText) || _shown.Filter is not null);

    private bool CanGoBack => !IsRunning && _offset > 0;

    /// <summary>Loads the current page again, or the first page of a new tab. Runs the SQL instead when it was edited.</summary>
    [RelayCommand(CanExecute = nameof(CanLoad))]
    private async Task RefreshAsync()
    {
        _typing.Cancel(); // no need to wait for the pause
        if (await MayLeavePageAsync())
        {
            _primaryKey = null; // the table may have been altered
            await (IsSqlVisible && IsSqlEdited ? RunSqlAsync() : LoadAsync(_offset, _shown));
        }
    }

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private Task NextPageAsync() => LeavePageAsync(_offset + PageSize, _shown);

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private Task PreviousPageAsync() => LeavePageAsync(Math.Max(0, _offset - PageSize), _shown);

    /// <summary>
    /// Sorts the whole table by a column and goes to the first page. The same column again
    /// sorts descending, and a third time returns to primary key order, or to that of the typed SQL.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanLoad))]
    private Task SortAsync(string column)
    {
        var sort = _shown.Sort?.Name != column ? new SortColumn(column)
            : !_shown.Sort.Descending ? new SortColumn(column, Descending: true)
            : null;
        return LeavePageAsync(0, _shown with { Sort = sort });
    }

    /// <summary>Shows the first page of the rows that match the filter box, or of all rows when it is blank.</summary>
    [RelayCommand(CanExecute = nameof(CanLoad))]
    private Task ApplyFilterAsync() =>
        LeavePageAsync(0, _shown with { Filter = string.IsNullOrWhiteSpace(FilterText) ? null : FilterText.Trim() });

    [RelayCommand(CanExecute = nameof(CanClearFilter))]
    private async Task ClearFilterAsync()
    {
        if (await MayLeavePageAsync())
        {
            FilterText = "";
            await LoadAsync(0, _shown with { Filter = null });
        }
    }

    // ---- the SQL behind the rows ----

    private ISqlDialect Dialect => Manager.Providers.Get(Profile.ProviderId).Dialect;

    /// <summary>The SQL as it runs: without a semicolon at the end, which means nothing here.</summary>
    private string TypedSql => Dialect.SplitStatements(SqlText) is [var only] ? only.Text : SqlText.Trim();

    /// <summary>True when the SQL is not that of the rows on screen. Blank SQL does not count: there is nothing to run.</summary>
    private bool IsSqlEdited => Dialect.SplitStatements(SqlText).Count > 0 && TypedSql != (_shown.Sql ?? _tableSql);

    private bool CanResetSql => !IsRunning && (_shown.Sql is not null || TypedSql != _tableSql);

    partial void OnSqlTextChanged(string value)
    {
        _typing.Cancel();
        if (!_isSettingSql)
        {
            _typing = new CancellationTokenSource();
            LiveRun = RunWhenTypingPausesAsync(_typing.Token);
        }
    }

    private void SetSqlText(string sql)
    {
        _isSettingSql = true;
        SqlText = sql;
        _isSettingSql = false;
    }

    /// <summary>
    /// Nobody asked for this run, so it asks nothing either: it leaves unsaved changes alone, and
    /// the server refuses SQL that would change data.
    /// </summary>
    private async Task RunWhenTypingPausesAsync(CancellationToken typing)
    {
        try
        {
            await Task.Delay(TypingPause, typing);
        }
        catch (OperationCanceledException)
        {
            return; // more was typed
        }

        while (IsRunning && !_isSaving)
        {
            await CancelAsync(); // the rows being loaded are out of date already
            await _loading;
            if (typing.IsCancellationRequested)
            {
                return;
            }
        }

        if (!IsSqlEdited)
        {
            if (HasError && Data is not null)
            {
                ErrorText = ""; // a mistake was undone, and the rows still match
                StatusText = _pageStatus;
            }
        }
        else if (HasUnsavedChanges)
        {
            StatusText = "The SQL has not run, because there are unsaved changes. Save or discard them, then press F5.";
        }
        else
        {
            await RunSqlAsync();
        }
    }

    /// <summary>Shows the first page of what the SQL returns. The SQL of the table's own rows leads back to them.</summary>
    private async Task RunSqlAsync()
    {
        string sql = TypedSql;
        if (sql != _tableSql && Dialect.SplitStatements(sql).Count > 1)
        {
            ErrorText = "Only one statement can run here.";
            StatusText = "The SQL has not run.";
            return;
        }

        // The SQL of the table has its filter and order in it. A filter set later is not in the SQL, so it stays.
        await LoadAsync(0, sql == _tableSql ? _table : new RowSource(sql, _shown.Sql is null ? null : _shown.Filter, null));
    }

    /// <summary>Gives up the edited SQL and shows the table's own rows again.</summary>
    [RelayCommand(CanExecute = nameof(CanResetSql))]
    private async Task ResetSqlAsync()
    {
        SetSqlText(_tableSql);
        if (_shown.Sql is not null)
        {
            await LoadAsync(0, _table);
        }
        else if (Data is not null)
        {
            ErrorText = "";
            StatusText = _pageStatus;
        }
    }

    // ---- editing ----

    private TableEdits? Edits => Data?.Edits;

    private bool CanToggleEditMode => !IsRunning && Edits is not null;

    private bool CanEdit => !IsRunning && IsEditMode && Edits is { LockReason: null };

    private bool CanSave => CanEdit && HasUnsavedChanges;

    private bool CanDeleteRows => CanEdit && Data!.SelectedRows.Count > 0;

    private bool CanSetNull => CanEdit && Data!.CurrentCell is { } cell && Edits!.CanSetNull(cell.Row, cell.Column);

    /// <summary>Turns edit mode on or off. Turning it off gives up unsaved changes, so it asks first.</summary>
    [RelayCommand(CanExecute = nameof(CanToggleEditMode))]
    private async Task ToggleEditModeAsync()
    {
        if (!IsEditMode)
        {
            IsEditMode = true;
        }
        else if (await MayLeavePageAsync())
        {
            Edits?.Discard();
            ErrorText = "";
            IsEditMode = false;
        }
        else
        {
            OnPropertyChanged(nameof(IsEditMode)); // the button has already switched itself off
        }
    }

    /// <summary>Saves all changes in one transaction and loads the page again, to show what the server made of them.</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (DesignBusy?.Invoke() == true)
        {
            StatusText = "Wait for the table design to finish applying.";
            return;
        }
        Data?.FinishCellEdit?.Invoke();
        if (Edits is not { HasChanges: true } edits)
        {
            return;
        }

        int count = edits.ChangeCount;
        if (!await TrySaveAsync(edits))
        {
            return;
        }

        string saved = $"Saved {RowCount(count)}.";
        await LoadAsync(_offset, _shown);
        StatusText = Edits is { LockReason: null } ? $"{saved} {StatusText}" : $"{saved} The rows could not be loaded again: refresh to edit them.";
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Discard()
    {
        Data?.FinishCellEdit?.Invoke();
        Edits?.Discard();
        ErrorText = "";
        StatusText = "Discarded the changes.";
    }

    /// <summary>Adds an empty row below the others and starts editing it.</summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void AddRow()
    {
        Data?.FinishCellEdit?.Invoke();
        if (Edits is { } edits)
        {
            var row = edits.AddRow();
            int column = edits.FirstEditableColumn(row);
            Data!.ShowRow?.Invoke(row, column < 0 ? null : column);
        }
    }

    /// <summary>Marks the selected rows for deletion, or takes the marks away when all of them have one.</summary>
    [RelayCommand(CanExecute = nameof(CanDeleteRows))]
    private void DeleteRows()
    {
        Data?.FinishCellEdit?.Invoke();
        if (Edits?.ToggleDeleted(Data!.SelectedRows.ToList()) is { } refused)
        {
            StatusText = refused;
        }
    }

    [RelayCommand(CanExecute = nameof(CanSetNull))]
    private void SetNull()
    {
        if (Data?.CurrentCell is { } cell)
        {
            Data.FinishCellEdit?.Invoke();
            Edits?.SetNull(cell.Row, cell.Column);
        }
    }

    /// <summary>Returns true when everything was saved. Otherwise all changes are still here.</summary>
    private async Task<bool> TrySaveAsync(TableEdits edits)
    {
        var changes = edits.GetChanges();
        _invalidJsonRow = null;
        foreach (var (row, _) in changes)
        {
            row.HasFailed = false;
        }
        // Inline edits can reach the table without opening the JSON editor.
        foreach (var (row, _) in changes)
        {
            if (edits.JsonError(row) is { } error)
            {
                _invalidJsonRow = row;
                row.HasFailed = true;
                ErrorText = error;
                StatusText = "Fix the highlighted row before saving. Nothing was saved.";
                Data?.ShowRow?.Invoke(row, null);
                return false;
            }
        }

        _cancel = new CancellationTokenSource();
        var ct = _cancel.Token;
        _isSaving = true;
        IsRunning = true;
        ErrorText = "";
        try
        {
            StatusText = Session is null ? $"Connecting to {Profile.Name}…" : "Saving…";
            var session = await GetSessionAsync(ct);
            StatusText = "Saving…";
            var request = new TableChanges(Table.Schema, Table.Name, changes.Select(c => c.Change).ToList());
            if (await session.Writer.SaveAsync(request, ct) is not { } failure)
            {
                edits.AcceptSaved();
                return true;
            }

            ErrorText = failure.Message;
            StatusText = "Nothing was saved. Your changes are still here.";
            if (failure.RowIndex is { } index)
            {
                changes[index].Row.HasFailed = true;
                Data?.ShowRow?.Invoke(changes[index].Row, null);
            }
        }
        catch (SaveOutcomeUnknownException ex)
        {
            ErrorText = ex.Message;
            StatusText = "The connection was lost while saving. Your changes may have been saved: refresh to see, before saving again.";
            await DropSessionAsync();
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            StatusText = "Cancelled. Nothing was saved.";
        }
        catch (Exception ex)
        {
            ErrorText = ex.Message;
            StatusText = "Connection failed. Nothing was saved. Your changes are still here.";
            await DropSessionAsync();
        }
        finally
        {
            _isSaving = false;
            IsRunning = false;
        }
        return false;
    }

    private void OnEditsChanged()
    {
        if (_invalidJsonRow is { } row && (!row.HasFailed || Data?.Rows.Contains(row) != true))
        {
            _invalidJsonRow = null;
            ErrorText = "";
            StatusText = _pageStatus;
        }
        int count = Edits?.ChangeCount ?? 0;
        ChangesText = count == 0 ? "" : $"{RowCount(count)} not saved";
        HasUnsavedChanges = count > 0 || Edits is { HasOpenEdit: true };
        NotifyEditCommandsChanged();
    }

    private static string RowCount(int count) => count == 1 ? "1 row" : $"{count:N0} rows";

    public override async Task<bool> ConfirmCloseAsync()
    {
        if (_isSaving)
        {
            return Confirm is not null
                && await Confirm($"{FullName} is still being saved. Close it anyway? The changes may be lost.");
        }
        return await MayLeavePageAsync();
    }

    /// <summary>Loading replaces the rows, and with them the changes, so it asks first.</summary>
    private async Task<bool> MayLeavePageAsync()
    {
        Data?.FinishCellEdit?.Invoke();
        return Edits is not { HasChanges: true } edits
            || (Confirm is not null && await Confirm($"Discard the unsaved changes to {RowCount(edits.ChangeCount)} of {FullName}?"));
    }

    private async Task LeavePageAsync(long offset, RowSource source)
    {
        if (await MayLeavePageAsync())
        {
            await LoadAsync(offset, source);
        }
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private async Task CancelAsync()
    {
        StatusText = "Cancelling…";
        _cancel.Cancel(); // stops connecting and reading the key
        if (Session is { } session)
        {
            await session.Queries.CancelAsync(); // stops the page query on the server
        }
    }

    public override ValueTask DisposeAsync()
    {
        _typing.Cancel();
        _cancel.Cancel();
        return base.DisposeAsync();
    }

    private Task LoadAsync(long offset, RowSource source) => _loading = LoadPageAsync(offset, source);

    private async Task LoadPageAsync(long offset, RowSource source)
    {
        int revision = _structureRevision;
        _cancel = new CancellationTokenSource();
        var ct = _cancel.Token;
        IsRunning = true;
        if (source.Sql is null)
        {
            ErrorText = ""; // that of typed SQL stays until the outcome is known, or it would flicker while typing
        }
        try
        {
            StatusText = Session is null ? $"Connecting to {Profile.Name}…" : "Loading…";
            var session = await GetSessionAsync(ct);
            StatusText = "Loading…";
            if (_primaryKey is null)
            {
                var key = await session.Metadata.GetPrimaryKeyAsync(Table, ct);
                _columns = Table.Kind == DbObjectKind.Table && key.Count > 0 ? await session.Metadata.GetColumnsAsync(Table, ct) : [];
                _foreignKeys = Table.Kind == DbObjectKind.Table ? await session.Metadata.GetForeignKeysAsync(Table, ct) : [];
                _primaryKey = key;
            }
            ct.ThrowIfCancellationRequested();

            if (_structureRevision != revision) return;
            var dialect = Dialect;
            var request = new TablePageRequest(Table.Schema, Table.Name)
            {
                Query = source.Sql,
                Filter = source.Filter,
                OrderBy = OrderFor(source.Sort, source.Sql is null ? _primaryKey : []), // typed SQL may not return the key
                Limit = PageSize,
                Offset = offset,
            };
            // Rows are read on a worker thread; only the finished page crosses to the UI thread.
            var page = await Task.Run(() => TableDataReader.ReadPageAsync(session, dialect, request), CancellationToken.None);
            if (_structureRevision != revision) return;

            // Only now: after a failure the old rows stay, and so do their position, order and filter.
            var previous = _shown;
            _offset = offset;
            _shown = source;
            HasNextPage = page.HasMore;
            Show(page, dialect);
            ShowSource(previous, dialect.BuildTableQuery(request));
            ErrorText = "";
            StatusText = _pageStatus = Describe(page);
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            ErrorText = "";
            StatusText = "Cancelled.";
        }
        catch (StatementFailedException ex)
        {
            ErrorText = ex.Message;
            StatusText = Data is null ? "Loading failed." : "Loading failed. The rows shown are from the last successful load.";
        }
        catch (Exception ex)
        {
            // Not a statement error: the connection itself failed. Drop the session so
            // the next load reconnects.
            ErrorText = ex.Message;
            StatusText = "Connection failed.";
            await DropSessionAsync();
        }
        finally
        {
            if (_structureRevision != revision) _primaryKey = null;
            IsRunning = false;
        }
    }

    /// <summary>Brings the filter box and the SQL in line with new rows, but leaves alone what was typed and has not run.</summary>
    private void ShowSource(RowSource previous, string tableSql)
    {
        if (_shown.Filter != previous.Filter && FilterText.Trim() == (previous.Filter ?? ""))
        {
            FilterText = _shown.Filter ?? "";
        }
        if (_shown.Sql is null)
        {
            // Not when it is the same already: setting it would move the caret.
            bool follow = TypedSql == _tableSql && _tableSql != tableSql;
            _table = _shown;
            _tableSql = tableSql;
            if (follow)
            {
                SetSqlText(tableSql);
            }
        }
        ResetSqlCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(TitleTip));
    }

    /// <summary>The key breaks ties, so that rows with equal values keep their place between pages.</summary>
    private static List<SortColumn> OrderFor(SortColumn? sort, IReadOnlyList<string> primaryKey)
    {
        var order = primaryKey.Where(name => name != sort?.Name).Select(name => new SortColumn(name)).ToList();
        if (sort is not null)
        {
            order.Insert(0, sort);
        }
        return order;
    }

    private void Show(TablePage page, ISqlDialect dialect)
    {
        // The columns of typed SQL may hold anything, so they cannot be written back to the table.
        bool editable = !Profile.ReadOnly && _shown.Sql is null && Table.Kind == DbObjectKind.Table && TableEdits.CanTrack(page.Columns, _primaryKey!);
        // For the same reason, a column of typed SQL need not be the one with the foreign key.
        var links = _shown.Sql is null ? new TableLinks(dialect, page.Columns, _foreignKeys) : null;
        // Keep the same result while the columns match, so the grid keeps its column widths.
        if (Data is { } data && data.Columns.SequenceEqual(page.Columns) && data.Edits is not null == editable
            && (data.Links?.Targets ?? []).SequenceEqual(links?.Targets ?? []))
        {
            data.CurrentCell = null;
            data.SelectedRows = [];
            data.Rows.Clear();
            data.Links = links; // the cells of the new rows ask it
            data.AddRows(page.Rows, PageSize);
        }
        else
        {
            data = new ResultSetViewModel(Title, page.Columns)
            {
                SortCommand = SortCommand,
                EditRefused = reason => StatusText = reason,
                Links = links,
                FollowLink = link => OpenLink?.Invoke(link),
            };
            data.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(ResultSetViewModel.SelectedRows) or nameof(ResultSetViewModel.CurrentCell))
                {
                    NotifyEditCommandsChanged();
                }
            };
            data.AddRows(page.Rows, PageSize);
        }
        data.Sort = _shown.Sort;
        data.Edits = editable ? new TableEdits(dialect, page.Columns, _primaryKey!, _columns, data.Rows) : null;
        if (data.Edits is { } edits)
        {
            edits.Changed += OnEditsChanged;
        }
        IsEditMode &= editable; // the table may have lost its key
        Data = data; // last: the view reads the rest of it now
        OnEditsChanged();
    }

    private string Describe(TablePage page)
    {
        string rows = page.Rows.Count > 0
            ? $"Rows {_offset + 1:N0}–{_offset + page.Rows.Count:N0}" + (page.HasMore ? ", more available" : "")
            : _offset > 0 ? $"No rows after {_offset:N0}" : "No rows";
        string order = _shown.Sql is null && _primaryKey is { Count: > 0 } || (_offset == 0 && !page.HasMore)
            ? ""
            : _shown.Sql is not null ? " Unless the SQL orders them, rows may repeat or be missing between pages."
            : " No primary key, so rows may repeat or be missing between pages.";
        string where = _shown.Filter is null ? "" : $" where {_shown.Filter}";
        string readOnly = Edits is not null ? ""
            : Profile.ReadOnly ? " Read-only connection."
            : _shown.Sql is not null ? " Read-only: these are the rows of your SQL."
            : Table.Kind != DbObjectKind.Table ? " Read-only: this is a view."
            : order.Length > 0 ? " Read-only."
            : " Read-only: the table has no primary key.";
        return $"{rows}{where}. Loaded in {page.Elapsed.TotalMilliseconds:N0} ms.{readOnly}{order}";
    }
}
