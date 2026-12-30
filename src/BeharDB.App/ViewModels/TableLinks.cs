using System.Collections.Generic;
using System.Linq;
using BeharDB.Providers.Abstractions;

namespace BeharDB.App.ViewModels;

/// <summary>Where a foreign key value leads: a table, and the condition that finds the row in it.</summary>
public sealed record TableLink(DbObjectNode Table, string Filter)
{
    public override string ToString() => $"{TableLinks.FullName(Table)} where {Filter}";
}

/// <summary>Finds the rows that the foreign keys of a table refer to.</summary>
public sealed class TableLinks
{
    private readonly ISqlDialect _dialect;
    private readonly IReadOnlyList<ColumnInfo> _columns;
    private readonly List<(ForeignKey Key, int[] Columns)> _keys;

    public TableLinks(ISqlDialect dialect, IReadOnlyList<ColumnInfo> columns, IReadOnlyList<ForeignKey> foreignKeys)
    {
        _dialect = dialect;
        _columns = columns;
        var indexes = columns.Index().ToDictionary(c => c.Item.Name, c => c.Index);
        // The simplest key first: with several on one column, it is the one most likely meant.
        _keys = foreignKeys
            .Where(k => k.Columns.All(indexes.ContainsKey))
            .OrderBy(k => k.Columns.Count)
            .Select(k => (k, k.Columns.Select(name => indexes[name]).ToArray()))
            .ToList();
        Targets = Enumerable.Range(0, columns.Count).Select(TargetOf).ToList();
    }

    /// <summary>The names of the tables that each column refers to, or null for a column without a foreign key.</summary>
    public IReadOnlyList<string?> Targets { get; }

    public static string FullName(DbObjectNode table) => table.Schema is null ? table.Name : $"{table.Schema}.{table.Name}";

    private string? TargetOf(int column)
    {
        var names = _keys.Where(k => k.Columns.Contains(column)).Select(k => FullName(k.Key.Table)).Distinct().ToList();
        return names.Count == 0 ? null : string.Join(" or ", names);
    }

    /// <summary>
    /// Where the value of a cell leads, with changes that are not saved yet. Empty for a column without a
    /// foreign key, and when a part of the key is NULL: it then refers to no row.
    /// </summary>
    public IReadOnlyList<TableLink> Find(ResultRow row, int column) =>
        _keys.Where(k => k.Columns.Contains(column)).Select(k => ToLink(row, k.Key, k.Columns)).OfType<TableLink>().Distinct().ToList();

    private TableLink? ToLink(ResultRow row, ForeignKey key, int[] columns)
    {
        var values = new List<(string Column, string Text)>();
        for (int i = 0; i < columns.Length; i++)
        {
            if (TextOf(row, columns[i]) is not { } text)
            {
                return null;
            }
            values.Add((key.ReferencedColumns[i], text));
        }
        return new TableLink(key.Table, _dialect.BuildFilter(values));
    }

    private string? TextOf(ResultRow row, int column) =>
        row.EditOf(column) is { } edit ? edit.Text
        : row.Loaded[column] is null or DefaultValue ? null
        : _dialect.FormatForEdit(_columns[column], row.Loaded[column]!);
}
