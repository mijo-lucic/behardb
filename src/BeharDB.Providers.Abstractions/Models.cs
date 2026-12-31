namespace BeharDB.Providers.Abstractions;

[Flags]
public enum ProviderCapabilities
{
    None = 0,
    Schemas = 1 << 0,
    MultipleDatabases = 1 << 1,
    ServerSideCancel = 1 << 2,
    Sequences = 1 << 3,
    Explain = 1 << 4,

    /// <summary>The session's metadata is an <see cref="IDiagramMetadata"/>.</summary>
    Diagrams = 1 << 5,
}

/// <summary>
/// Connection settings. The password is resolved from the secret store just before
/// connecting and is never written to disk with the profile.
/// </summary>
public sealed record ConnectionProfile
{
    /// <summary>Stable key of the profile; the secret store files the password under it.</summary>
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Name { get; init; }
    public required string ProviderId { get; init; }
    public string? Host { get; init; }
    public int? Port { get; init; }
    public string? Database { get; init; }
    public string? Username { get; init; }
    public string? Password { get; init; }

    /// <summary>List every database of the server under the connection, not only <see cref="Database"/>.</summary>
    public bool ShowAllDatabases { get; init; }

    /// <summary>
    /// What the database is used for, such as "production", or null when not marked. Only the app
    /// reads it, to mark the connection; it does not change how BeharDB connects.
    /// </summary>
    public string? Environment { get; init; }

    /// <summary>
    /// Where the connection stands in the list, first to last. Connections that were never moved
    /// share 0 and stand in name order before the others.
    /// </summary>
    public int Position { get; init; }

    /// <summary>
    /// Only read through this connection: the connection manager then opens sessions that refuse changes,
    /// and does not restore, create or delete databases.
    /// </summary>
    public bool ReadOnly { get; init; }

    /// <summary>Engine-specific settings such as SSL mode.</summary>
    public IReadOnlyDictionary<string, string> Options { get; init; } = new Dictionary<string, string>();
}

public sealed record ServerInfo(string ProductName, string Version);

/// <param name="Text">The statement text, trimmed.</param>
/// <param name="StartOffset">Offset of the statement in the script it was split from.</param>
public sealed record SqlStatement(string Text, int StartOffset = 0);

public sealed record ExecuteOptions
{
    public int BatchSize { get; init; } = 1000;
    public int? TimeoutSeconds { get; init; }

    /// <summary>
    /// Fail without running anything when the text holds more than one statement. The driver or
    /// the server must enforce this, not a parser of ours that could read the text differently.
    /// </summary>
    public bool SingleStatement { get; init; }

    /// <summary>
    /// Fail when the statement would change data. Like <see cref="SingleStatement"/>, which this
    /// implies, the server must enforce it: statements run this way are not reviewed by the user first.
    /// Settings of the session, such as a search path, can still be changed and last.
    /// </summary>
    public bool ReadOnly { get; init; }
}

public sealed record SortColumn(string Name, bool Descending = false);

/// <summary>Which rows of a table or view to read.</summary>
public sealed record TablePageRequest(string? Schema, string Name)
{
    /// <summary>
    /// A query typed by the user whose rows are read instead of those of the table, or null. It goes
    /// into the statement unchanged, so run that with <see cref="ExecuteOptions.ReadOnly"/>.
    /// </summary>
    public string? Query { get; init; }

    /// <summary>
    /// A condition in the engine's SQL, as typed by the user, or null for all rows. It goes into the
    /// statement unchanged, so run that with <see cref="ExecuteOptions.SingleStatement"/>.
    /// </summary>
    public string? Filter { get; init; }

    /// <summary>Columns to order by. When empty, the server picks the order and pages may overlap.</summary>
    public IReadOnlyList<SortColumn> OrderBy { get; init; } = [];

    public required int Limit { get; init; }

    public long Offset { get; init; }
}

public sealed record ColumnInfo(string Name, string DataTypeName, Type ClrType);

public abstract record QueryEvent;

public sealed record ResultSetStarted(IReadOnlyList<ColumnInfo> Columns) : QueryEvent;

/// <summary>Rows in column order; a database NULL is a null reference.</summary>
public sealed record RowBatch(IReadOnlyList<object?[]> Rows) : QueryEvent;

/// <summary>Stands in a row for a value that the driver cannot convert to a .NET type.</summary>
public sealed record UnreadableValue(string DataTypeName)
{
    public override string ToString() => $"<unreadable {DataTypeName}>";
}

public sealed record StatementCompleted(long RowsAffected, TimeSpan Elapsed) : QueryEvent;

/// <param name="Position">1-based character position in the statement, when the server reports one.</param>
public sealed record QueryFailed(string Message, string? SqlState, int? Position) : QueryEvent;

/// <param name="HasDefault">The server fills the column in when an insert leaves it out.</param>
/// <param name="IsReadOnly">Only the server sets it: a generated column or a "generated always" identity.</param>
public sealed record TableColumn(string Name, bool IsNullable, bool HasDefault, bool IsReadOnly);

/// <summary>A reference from the columns of one table to a row of another, or of the same one.</summary>
/// <param name="Columns">The columns that hold the reference.</param>
/// <param name="Table">The table they refer to.</param>
/// <param name="ReferencedColumns">The columns of <paramref name="Table"/>, in the order of <paramref name="Columns"/>.</param>
public sealed record ForeignKey(IReadOnlyList<string> Columns, DbObjectNode Table, IReadOnlyList<string> ReferencedColumns);

/// <summary>A value as it was loaded, which finds a row again and shows that it has not changed since.</summary>
public sealed record LoadedValue(ColumnInfo Column, object? Value);

/// <param name="Text">The value in the engine's input format, or null for a database NULL.</param>
public sealed record NewValue(string Column, string? Text);

public abstract record RowChange;

/// <param name="Values">Columns left out get their default.</param>
public sealed record RowInsert(IReadOnlyList<NewValue> Values) : RowChange;

/// <param name="Key">The primary key as loaded.</param>
/// <param name="Expected">Other values that must still be as loaded, or the update is a conflict.</param>
public sealed record RowUpdate(
    IReadOnlyList<LoadedValue> Key, IReadOnlyList<LoadedValue> Expected, IReadOnlyList<NewValue> Values) : RowChange;

/// <param name="Key">The primary key as loaded.</param>
public sealed record RowDelete(IReadOnlyList<LoadedValue> Key) : RowChange;

/// <summary>Changes to one table. The writer deletes first, then updates, then inserts.</summary>
public sealed record TableChanges(string? Schema, string Name, IReadOnlyList<RowChange> Rows);

/// <param name="RowIndex">Position in <see cref="TableChanges.Rows"/>, or null when the commit itself was refused.</param>
public sealed record SaveFailure(int? RowIndex, string Message, string? SqlState);

/// <summary>The connection was lost during a commit, so the changes may or may not have been saved.</summary>
public sealed class SaveOutcomeUnknownException(Exception inner) : Exception(inner.Message, inner);

public enum DbObjectKind
{
    Database,
    Schema,
    Table,
    View,
    MaterializedView,
    Function,
    Sequence,
}

public sealed record DbObjectNode(DbObjectKind Kind, string Name, string? Schema = null, bool HasChildren = false);
