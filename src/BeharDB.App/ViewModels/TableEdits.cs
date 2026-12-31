using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using BeharDB.Providers.Abstractions;

namespace BeharDB.App.ViewModels;

/// <summary>
/// The unsaved changes to one page of a table, and the rules for making them. Nothing here
/// touches the database; <see cref="TableDataTabViewModel"/> saves what <see cref="GetChanges"/> returns.
/// </summary>
public sealed class TableEdits
{
    private readonly ISqlDialect _dialect;
    private readonly IReadOnlyList<ColumnInfo> _columns;
    private readonly TableColumn?[] _details;
    private readonly int[] _key;
    private readonly ObservableCollection<ResultRow> _rows;
    private bool _hasOpenEdit;

    /// <param name="primaryKey">Not empty, and all of it among the columns: see <see cref="CanTrack"/>.</param>
    public TableEdits(
        ISqlDialect dialect,
        IReadOnlyList<ColumnInfo> columns,
        IReadOnlyList<string> primaryKey,
        IReadOnlyList<TableColumn> details,
        ObservableCollection<ResultRow> rows)
    {
        _dialect = dialect;
        _columns = columns;
        _details = columns.Select(c => details.FirstOrDefault(d => d.Name == c.Name)).ToArray();
        _key = primaryKey.Select(name => columns.Index().First(c => c.Item.Name == name).Index).ToArray();
        _rows = rows;
    }

    /// <summary>False when the rows cannot be told apart, so that none could be saved safely.</summary>
    public static bool CanTrack(IReadOnlyList<ColumnInfo> columns, IReadOnlyList<string> primaryKey) =>
        primaryKey.Count > 0 && primaryKey.All(name => columns.Any(c => c.Name == name));

    /// <summary>Raised after every change to the rows, and when an edit is opened or closed.</summary>
    public event Action? Changed;

    /// <summary>True while the page is loading or being saved.</summary>
    public bool IsBusy { get; set; }

    /// <summary>Why nothing can be changed until the page is loaded again, or null.</summary>
    public string? LockReason { get; set; }

    /// <summary>Set by the view: a cell editor holds typed text that is not in the row yet.</summary>
    public bool HasOpenEdit
    {
        get => _hasOpenEdit;
        set
        {
            if (_hasOpenEdit != value)
            {
                _hasOpenEdit = value;
                Changed?.Invoke();
            }
        }
    }

    public int ChangeCount => _rows.Count(r => r.IsChanged);

    public bool HasChanges => _rows.Any(r => r.IsChanged);

    /// <summary>Why a cell cannot be edited, in words for the user; null when it can.</summary>
    public string? WhyReadOnly(ResultRow row, int column)
    {
        string name = _columns[column].Name;
        if (IsBusy)
        {
            return "Rows cannot be edited while they are being loaded or saved.";
        }
        if (LockReason is not null)
        {
            return LockReason;
        }
        if (row.IsDeleted)
        {
            return "This row is marked for deletion.";
        }
        if (_details[column] is not { IsReadOnly: false })
        {
            return $"Only the database can set {name}.";
        }
        if (row.IsNew)
        {
            return null;
        }
        return WhyNotFound(row)
            ?? (row.Loaded[column] is { } value && _dialect.FormatForEdit(_columns[column], value) is null
                ? $"This value of type {_columns[column].DataTypeName} can only be viewed."
                : null);
    }

    /// <summary>A row whose key has no exact text could not be found again.</summary>
    private string? WhyNotFound(ResultRow row) =>
        _key.All(i => row.Loaded[i] is { } value && _dialect.FormatForEdit(_columns[i], value) is not null)
            ? null
            : "This row cannot be changed: its primary key can only be viewed.";

    /// <summary>The text a cell editor starts with; empty for NULL and for a default.</summary>
    public string GetEditText(ResultRow row, int column) => CurrentText(row, column) ?? "";

    private string? CurrentText(ResultRow row, int column) =>
        row.EditOf(column) is { } edit ? edit.Text : LoadedText(row, column);

    private string? LoadedText(ResultRow row, int column) =>
        row.IsNew || row.Loaded[column] is not { } value ? null : _dialect.FormatForEdit(_columns[column], value);

    /// <summary>
    /// Takes over the text of a cell editor in which something was typed. An empty text means NULL
    /// in a column whose type has no empty value. Keep empty JSON for validation so a blank
    /// document cannot silently replace a value with SQL NULL.
    /// </summary>
    public void SetText(ResultRow row, int column, string text) =>
        Set(row, column, text.Length == 0 && !JsonCell.IsJson(_columns[column]) && !_dialect.AcceptsEmptyText(_columns[column]) ? null : text);

    internal string? JsonError(ResultRow row)
    {
        if (!row.IsDeleted && row.HasEdits)
        {
            for (int i = 0; i < _columns.Count; i++)
            {
                if (row.EditOf(i)?.Text is { } text && JsonCell.IsJson(_columns[i]) && JsonCell.Validate(text) is { } error)
                {
                    return $"Column {_columns[i].Name}. {error.Message}";
                }
            }
        }
        return null;
    }

    public void SetBoolean(ResultRow row, int column, bool value)
    {
        if (_dialect.FormatForEdit(_columns[column], value) is { } text)
        {
            Set(row, column, text);
        }
    }

    public void SetDate(ResultRow row, int column, DateOnly date)
    {
        // The provider's original text may include midnight even for a date column.
        bool original = row.Loaded[column] switch
        {
            DateOnly day => day == date,
            DateTime time => DateOnly.FromDateTime(time) == date,
            _ => false,
        };
        Set(row, column, original ? LoadedText(row, column) : date.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
    }

    public bool CanSetNull(ResultRow row, int column) =>
        WhyReadOnly(row, column) is null && _details[column] is { IsNullable: true };

    public void SetNull(ResultRow row, int column)
    {
        if (CanSetNull(row, column))
        {
            Set(row, column, null);
        }
    }

    private void Set(ResultRow row, int column, string? text)
    {
        if (WhyReadOnly(row, column) is not null)
        {
            return;
        }
        // Typing the old value again leaves nothing to save. In a new row even NULL differs from the default.
        row.SetEdit(column, !row.IsNew && text == LoadedText(row, column) ? null : new CellEdit(text));
        row.HasFailed = false;
        Changed?.Invoke();
    }

    public ResultRow AddRow()
    {
        var row = new ResultRow(
            _details.Select(d => d is { HasDefault: false } ? null : (object?)DefaultValue.Instance).ToArray(), isNew: true);
        _rows.Add(row);
        Changed?.Invoke();
        return row;
    }

    /// <summary>The first cell to fill in of a new row, or -1.</summary>
    public int FirstEditableColumn(ResultRow row)
    {
        var columns = Enumerable.Range(0, _columns.Count).Where(i => WhyReadOnly(row, i) is null).ToList();
        return columns.Where(i => row[i] is not DefaultValue).Concat(columns).DefaultIfEmpty(-1).First();
    }

    /// <summary>
    /// Marks rows for deletion, or takes the mark away when all of them have it. A new row is simply removed.
    /// </summary>
    /// <returns>Why some rows were left alone, or null.</returns>
    public string? ToggleDeleted(IReadOnlyCollection<ResultRow> rows)
    {
        if (LockReason is not null)
        {
            return LockReason;
        }

        string? refused = null;
        bool delete = rows.Any(r => !r.IsDeleted);
        foreach (var row in rows)
        {
            if (row.IsNew)
            {
                _rows.Remove(row);
            }
            else if (WhyNotFound(row) is { } reason)
            {
                refused = reason;
            }
            else
            {
                row.IsDeleted = delete;
                row.HasFailed = false;
            }
        }
        Changed?.Invoke();
        return refused;
    }

    /// <summary>Puts every row back as it was loaded.</summary>
    public void Discard()
    {
        foreach (var row in _rows.Where(r => r.IsChanged).ToList())
        {
            if (row.IsNew)
            {
                _rows.Remove(row);
                continue;
            }
            row.ClearEdits();
            row.IsDeleted = false;
            row.HasFailed = false;
        }
        Changed?.Invoke();
    }

    /// <summary>What to save, each change with its row.</summary>
    public IReadOnlyList<(ResultRow Row, RowChange Change)> GetChanges() =>
        _rows.Where(r => r.IsChanged).Select(r => (r, ToChange(r))).ToList();

    private RowChange ToChange(ResultRow row)
    {
        var edited = Enumerable.Range(0, _columns.Count).Where(i => row.EditOf(i) is not null).ToList();
        var values = edited.Select(i => new NewValue(_columns[i].Name, row.EditOf(i)!.Text)).ToList();
        if (row.IsNew)
        {
            return new RowInsert(values);
        }

        var key = _key.Select(i => new LoadedValue(_columns[i], row.Loaded[i])).ToList();
        return row.IsDeleted
            ? new RowDelete(key)
            : new RowUpdate(key, edited.Except(_key).Select(i => new LoadedValue(_columns[i], row.Loaded[i])).ToList(), values);
    }

    /// <summary>
    /// Call after a save: the rows show what was saved and count as unchanged. What the server made of
    /// the values is not known, so nothing can be edited until the page has been loaded again.
    /// </summary>
    public void AcceptSaved()
    {
        LockReason = "The changes were saved. Refresh to edit again.";
        for (int i = _rows.Count - 1; i >= 0; i--)
        {
            var row = _rows[i];
            if (row.IsDeleted)
            {
                _rows.RemoveAt(i);
            }
            else if (row.IsChanged)
            {
                _rows[i] = new ResultRow(Enumerable.Range(0, _columns.Count).Select(c => row[c]).ToArray());
            }
        }
        Changed?.Invoke();
    }
}
