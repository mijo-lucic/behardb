using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using BeharDB.Providers.Abstractions;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BeharDB.App.ViewModels;

/// <summary>One result set of a query: its columns and the rows loaded so far.</summary>
public sealed partial class ResultSetViewModel : ViewModelBase
{
    public ResultSetViewModel(string title, IReadOnlyList<ColumnInfo> columns)
    {
        Title = title;
        Columns = columns;
    }

    public string Title { get; }

    public IReadOnlyList<ColumnInfo> Columns { get; }

    public ObservableCollection<ResultRow> Rows { get; } = [];

    /// <summary>The unsaved changes to the rows, or null when they can only be viewed, as for a query.</summary>
    public TableEdits? Edits { get; set; }

    /// <summary>What the foreign keys of the rows refer to, or null when the rows are not those of a table.</summary>
    public TableLinks? Links { get; set; }

    /// <summary>Called by the view when the user follows a foreign key.</summary>
    public Action<TableLink>? FollowLink { get; init; }

    /// <summary>True while cells can be edited: the rows have <see cref="Edits"/> and edit mode is on.</summary>
    [ObservableProperty]
    public partial bool IsEditable { get; set; }

    /// <summary>Set by the view: the rows that are selected.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ResultRow> SelectedRows { get; set; } = [];

    /// <summary>Set by the view: the cell that has the focus, or null.</summary>
    [ObservableProperty]
    public partial (ResultRow Row, int Column)? CurrentCell { get; set; }

    /// <summary>Set by the view: moves the text of an open cell editor into its row and closes the editor.</summary>
    public Action? FinishCellEdit { get; set; }

    /// <summary>Set by the view: scrolls to a row and selects it. With a column, starts editing that cell.</summary>
    public Action<ResultRow, int?>? ShowRow { get; set; }

    /// <summary>Called by the view when the user tries to edit a cell that cannot be edited, with the reason.</summary>
    public Action<string>? EditRefused { get; set; }

    /// <summary>
    /// Runs when a column header is clicked, with the column name. Null when the result cannot
    /// be sorted, as for a query: its order is part of the statement.
    /// </summary>
    public ICommand? SortCommand { get; init; }

    /// <summary>The column the rows are sorted by, marked in its header; null for the default order.</summary>
    [ObservableProperty]
    public partial SortColumn? Sort { get; set; }

    /// <summary>True when loading stopped at the row limit and the result has more rows.</summary>
    [ObservableProperty]
    public partial bool IsTruncated { get; set; }

    /// <summary>Adds rows up to the limit. Returns true when the limit was reached.</summary>
    public bool AddRows(IReadOnlyList<object?[]> rows, int maxRows)
    {
        foreach (var row in rows)
        {
            if (Rows.Count >= maxRows)
            {
                IsTruncated = true;
                return true;
            }
            Rows.Add(new ResultRow(row));
        }
        return false;
    }
}

public static class CellFormatter
{
    public const string NullText = "NULL";

    /// <summary>Text shown in a grid cell. Culture-invariant so values can be pasted back into SQL.</summary>
    public static string Format(object? value) => value switch
    {
        null or DBNull => NullText,
        string s => s,
        bool b => b ? "true" : "false",
        byte[] bytes => bytes.Length <= 32
            ? "\\x" + Convert.ToHexString(bytes)
            : "\\x" + Convert.ToHexString(bytes, 0, 32) + $"… ({bytes.Length} bytes)",
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        // A point in time, not a local one: without the offset, typing it back could mean another moment.
        DateTime { Kind: DateTimeKind.Utc } d => d.ToString("yyyy-MM-dd HH:mm:ss.FFFFFF", CultureInfo.InvariantCulture) + "+00",
        DateTime d => d.ToString(d.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss.FFFFFF", CultureInfo.InvariantCulture),
        DateTimeOffset d => d.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFzzz", CultureInfo.InvariantCulture),
        Array array => "{" + string.Join(",", array.Cast<object?>().Select(Format)) + "}",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };
}
