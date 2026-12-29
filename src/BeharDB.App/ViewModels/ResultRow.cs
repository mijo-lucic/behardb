using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BeharDB.App.ViewModels;

/// <summary>A cell the user has changed but not saved.</summary>
/// <param name="Text">What was typed, or null for a database NULL.</param>
public sealed record CellEdit(string? Text);

/// <summary>Stands in a new row for a value that the server will fill in.</summary>
public sealed class DefaultValue
{
    public static readonly DefaultValue Instance = new();

    private DefaultValue()
    {
    }

    public override string ToString() => "DEFAULT";
}

/// <summary>
/// One row of a result: the values as loaded, and on top of them the changes that are not saved yet.
/// <see cref="TableEdits"/> decides which changes are allowed.
/// </summary>
public sealed partial class ResultRow : ObservableObject
{
    private readonly object?[] _loaded;
    private CellEdit?[]? _edits; // most rows are never edited, and a query may return very many

    public ResultRow(object?[] loaded, bool isNew = false)
    {
        _loaded = loaded;
        IsNew = isNew;
    }

    /// <summary>The value to show: the changed one, or else the one that was loaded.</summary>
    public object? this[int column] => EditOf(column) is { } edit ? edit.Text : _loaded[column];

    /// <summary>The values as they came from the server.</summary>
    public IReadOnlyList<object?> Loaded => _loaded;

    /// <summary>True for a row that was added here and is not in the database yet.</summary>
    public bool IsNew { get; }

    /// <summary>True when saving will delete the row.</summary>
    [ObservableProperty]
    public partial bool IsDeleted { get; set; }

    /// <summary>True when the last save stopped at this row.</summary>
    [ObservableProperty]
    public partial bool HasFailed { get; set; }

    public bool IsChanged => IsNew || IsDeleted || HasEdits;

    public bool HasEdits => _edits?.Any(e => e is not null) ?? false;

    public CellEdit? EditOf(int column) => _edits?[column];

    public void SetEdit(int column, CellEdit? edit)
    {
        if (EditOf(column) == edit)
        {
            return;
        }
        (_edits ??= new CellEdit?[_loaded.Length])[column] = edit;
        OnPropertyChanged("Item[]");
    }

    public void ClearEdits()
    {
        _edits = null;
        OnPropertyChanged("Item[]");
    }
}
