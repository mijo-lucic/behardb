using BeharDB.Providers.Abstractions;

namespace BeharDB.Core;

/// <param name="HasMore">True when the table has rows after this page.</param>
public sealed record TablePage(
    IReadOnlyList<ColumnInfo> Columns, IReadOnlyList<object?[]> Rows, bool HasMore, TimeSpan Elapsed);

/// <summary>The server rejected or cancelled the statement; the session is still usable.</summary>
public sealed class StatementFailedException(QueryFailed failure) : Exception(failure.Message)
{
    public QueryFailed Failure { get; } = failure;
}

public static class TableDataReader
{
    /// <summary>
    /// Reads one page of a table or view, or of the request's own query. Asks for one row more than the page holds to learn
    /// whether another page follows, which is much cheaper than counting the rows.
    /// </summary>
    /// <exception cref="StatementFailedException">The statement failed or was cancelled.</exception>
    public static async Task<TablePage> ReadPageAsync(
        IDbSession session, ISqlDialect dialect, TablePageRequest request, CancellationToken ct = default)
    {
        var statement = dialect.BuildPageQuery(request with { Limit = request.Limit + 1 });
        IReadOnlyList<ColumnInfo> columns = [];
        var rows = new List<object?[]>();
        var elapsed = TimeSpan.Zero;

        // The filter and the query are free text; they must not be able to add a statement of their own.
        // A query may also run while it is still being typed, so it must not change anything either.
        var options = new ExecuteOptions { SingleStatement = true, ReadOnly = request.Query is not null };
        await foreach (var e in session.Queries.ExecuteAsync(statement, options, ct))
        {
            switch (e)
            {
                case ResultSetStarted started:
                    columns = started.Columns;
                    break;
                case RowBatch batch:
                    rows.AddRange(batch.Rows);
                    break;
                case StatementCompleted completed:
                    elapsed = completed.Elapsed;
                    break;
                case QueryFailed failure:
                    throw new StatementFailedException(failure);
            }
        }

        bool hasMore = rows.Count > request.Limit;
        if (hasMore)
        {
            rows.RemoveRange(request.Limit, rows.Count - request.Limit);
        }
        return new TablePage(columns, rows, hasMore, elapsed);
    }
}
