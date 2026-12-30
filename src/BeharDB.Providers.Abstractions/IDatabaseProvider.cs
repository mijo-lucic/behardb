namespace BeharDB.Providers.Abstractions;

/// <summary>
/// Entry point of a database engine plugin. The core and the UI talk to an engine
/// only through this contract and never reference a driver directly.
/// </summary>
public interface IDatabaseProvider
{
    /// <summary>Stable identifier stored in connection profiles, for example "postgresql".</summary>
    string Id { get; }

    string DisplayName { get; }

    ProviderCapabilities Capabilities { get; }

    ISqlDialect Dialect { get; }

    Task<IDbSession> OpenSessionAsync(ConnectionProfile profile, CancellationToken ct = default);

    Task<ServerInfo> TestConnectionAsync(ConnectionProfile profile, CancellationToken ct = default);
}

/// <summary>One open connection context: an editor tab or the object tree owns one.</summary>
public interface IDbSession : IAsyncDisposable
{
    IQueryExecutor Queries { get; }

    IMetadataReader Metadata { get; }

    ITableWriter Writer { get; }
}

public interface IQueryExecutor
{
    /// <summary>
    /// Runs one statement and streams what happens: result set started, row batches,
    /// completion or failure. Consumers (grid, export) never hold the whole result.
    /// </summary>
    IAsyncEnumerable<QueryEvent> ExecuteAsync(
        SqlStatement statement,
        ExecuteOptions? options = null,
        CancellationToken ct = default);

    /// <summary>Asks the server to cancel the running statement.</summary>
    Task CancelAsync();
}

public interface ITableWriter
{
    /// <summary>
    /// Writes all changes in one transaction. When one fails, or no longer finds its row as it was
    /// loaded, nothing is written. Runs on the session's own connection. Cancelling writes nothing,
    /// but has no effect once the commit has been sent.
    /// </summary>
    /// <returns>Why nothing was saved, or null when everything was.</returns>
    /// <exception cref="SaveOutcomeUnknownException">The connection was lost during the commit.</exception>
    Task<SaveFailure?> SaveAsync(TableChanges changes, CancellationToken ct = default);
}

public interface IMetadataReader
{
    /// <summary>Children of a tree node; pass null for the top level of the connection.</summary>
    Task<IReadOnlyList<DbObjectNode>> GetChildrenAsync(DbObjectNode? parent, CancellationToken ct = default);

    /// <summary>
    /// Primary key columns of a table in key order; empty for views and tables without one.
    /// May use the session's own connection, so do not call it while a statement is running.
    /// </summary>
    Task<IReadOnlyList<string>> GetPrimaryKeyAsync(DbObjectNode table, CancellationToken ct = default);

    /// <summary>
    /// The columns of a table, with what an editor must know about them. Like the primary key,
    /// this may use the session's own connection.
    /// </summary>
    Task<IReadOnlyList<TableColumn>> GetColumnsAsync(DbObjectNode table, CancellationToken ct = default);

    /// <summary>
    /// The foreign keys of a table: what its own columns refer to, not what refers to it. Like the
    /// primary key, this may use the session's own connection.
    /// </summary>
    Task<IReadOnlyList<ForeignKey>> GetForeignKeysAsync(DbObjectNode table, CancellationToken ct = default);
}

public interface ISqlDialect
{
    string QuoteIdentifier(string name);

    /// <summary>Splits a script into statements, honouring the engine's quoting and comment rules.</summary>
    IReadOnlyList<SqlStatement> SplitStatements(string script);

    /// <summary>The statement that reads one page of a table or view, or of the request's own query, all columns.</summary>
    SqlStatement BuildPageQuery(TablePageRequest request);

    /// <summary>
    /// The query behind a page of a table or view, for the user to read and edit: with the filter and
    /// the order, but without the limits of the page. Typed back as the request's own query, it gives the same rows.
    /// </summary>
    string BuildTableQuery(TablePageRequest request);

    /// <summary>A condition for <see cref="TablePageRequest.Filter"/>: all of the columns have these values.</summary>
    /// <param name="values">At least one column, each with its value in the engine's input format.</param>
    string BuildFilter(IReadOnlyList<(string Column, string Text)> values);

    /// <summary>
    /// A loaded value as text that the engine reads back as exactly the same value, or null when
    /// there is no such text. Values without one can be shown but not edited.
    /// </summary>
    string? FormatForEdit(ColumnInfo column, object value);

    /// <summary>True when an empty text is a value of the column's type, as for text but not for a number.</summary>
    bool AcceptsEmptyText(ColumnInfo column);
}
