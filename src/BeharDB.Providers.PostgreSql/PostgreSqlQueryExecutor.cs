using System.Diagnostics;
using System.Runtime.CompilerServices;
using BeharDB.Providers.Abstractions;
using Npgsql;

namespace BeharDB.Providers.PostgreSql;

internal sealed class PostgreSqlQueryExecutor : IQueryExecutor
{
    private readonly NpgsqlConnection _connection;
    private volatile Action? _cancelCurrent;

    public PostgreSqlQueryExecutor(NpgsqlConnection connection) => _connection = connection;

    public async IAsyncEnumerable<QueryEvent> ExecuteAsync(
        SqlStatement statement,
        ExecuteOptions? options = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        options ??= new ExecuteOptions();
        var stopwatch = Stopwatch.StartNew();

        bool isSingle = options.SingleStatement || options.ReadOnly;

        // Rolled back when disposed. The server refuses to make it writable again once a query has begun, and
        // refuses what cannot run in a transaction, such as ALTER SYSTEM, which a read-only one would let through.
        await using var transaction = options.ReadOnly ? await _connection.BeginTransactionAsync(ct) : null;

        // A command may hold several statements separated by semicolons; an entry of a batch may not.
        await using var command = new NpgsqlCommand(statement.Text, _connection);
        await using var single = new NpgsqlBatch(_connection);
        if (options.ReadOnly)
        {
            single.BatchCommands.Add(new NpgsqlBatchCommand("set transaction read only"));
        }
        single.BatchCommands.Add(new NpgsqlBatchCommand(statement.Text));
        if (options.TimeoutSeconds is { } timeout)
        {
            command.CommandTimeout = timeout;
            single.Timeout = timeout;
        }

        _cancelCurrent = isSingle ? single.Cancel : command.Cancel;
        try
        {
            // A yield cannot sit inside a try block that has a catch, so failures
            // are captured here and reported after the block.
            NpgsqlDataReader? reader = null;
            QueryFailed? failure = null;
            try
            {
                reader = isSingle
                    ? await single.ExecuteReaderAsync(ct)
                    : await command.ExecuteReaderAsync(ct);
            }
            catch (NotSupportedException) when (isSingle)
            {
                failure = new QueryFailed("Only one statement can run here. Remove the semicolon.", null, null);
            }
            catch (Exception ex) when (TryToFailure(ex, ct) is { } mapped)
            {
                failure = mapped;
            }

            if (reader is null)
            {
                yield return failure!;
                yield break;
            }

            StatementCompleted completed;
            await using (reader)
            {
                bool hasResult = true;
                while (hasResult)
                {
                    if (reader.FieldCount > 0)
                    {
                        yield return new ResultSetStarted(ReadColumns(reader));

                        var batch = new List<object?[]>(options.BatchSize);
                        while (true)
                        {
                            bool hasRow;
                            try
                            {
                                hasRow = await reader.ReadAsync(ct);
                            }
                            catch (Exception ex) when (TryToFailure(ex, ct) is { } mapped)
                            {
                                failure = mapped;
                                break;
                            }

                            if (!hasRow)
                            {
                                break;
                            }

                            batch.Add(ReadRow(reader));
                            if (batch.Count >= options.BatchSize)
                            {
                                yield return new RowBatch(batch);
                                batch = new List<object?[]>(options.BatchSize);
                            }
                        }

                        if (batch.Count > 0)
                        {
                            yield return new RowBatch(batch);
                        }
                    }

                    if (failure is null)
                    {
                        try
                        {
                            hasResult = await reader.NextResultAsync(ct);
                        }
                        catch (Exception ex) when (TryToFailure(ex, ct) is { } mapped)
                        {
                            failure = mapped;
                        }
                    }

                    if (failure is not null)
                    {
                        yield return failure;
                        yield break;
                    }
                }

                completed = new StatementCompleted(Math.Max(reader.RecordsAffected, 0), stopwatch.Elapsed);
            }

            // Rolling back would undo the setting too, and the rest of a script may rely on it. Not even one
            // that makes transactions writable helps later statements: each starts by making its own read-only.
            if (transaction is not null && PostgreSqlDialect.IsSetting(statement.Text))
            {
                await transaction.CommitAsync(ct);
            }
            yield return completed;
        }
        finally
        {
            _cancelCurrent = null;
        }
    }

    public Task CancelAsync()
    {
        // Npgsql sends a cancel request to the server on a side connection.
        _cancelCurrent?.Invoke();
        return Task.CompletedTask;
    }

    private static IReadOnlyList<ColumnInfo> ReadColumns(NpgsqlDataReader reader)
    {
        var columns = new ColumnInfo[reader.FieldCount];
        for (int i = 0; i < columns.Length; i++)
        {
            columns[i] = new ColumnInfo(reader.GetName(i), reader.GetDataTypeName(i), ReadFieldType(reader, i));
        }
        return columns;
    }

    /// <summary>Npgsql throws instead of naming a type when it cannot read the column, for example a composite type.</summary>
    private static Type ReadFieldType(NpgsqlDataReader reader, int i)
    {
        try
        {
            return reader.GetFieldType(i);
        }
        catch (Exception ex) when (ex is InvalidCastException or NotSupportedException)
        {
            return typeof(object);
        }
    }

    private static object?[] ReadRow(NpgsqlDataReader reader)
    {
        var row = new object?[reader.FieldCount];
        for (int i = 0; i < row.Length; i++)
        {
            row[i] = reader.IsDBNull(i) ? null : ReadValue(reader, i);
        }
        return row;
    }

    /// <summary>One value without a .NET equivalent, such as a very large numeric, must not lose the whole result.</summary>
    private static object ReadValue(NpgsqlDataReader reader, int i)
    {
        try
        {
            return reader.GetValue(i);
        }
        catch (Exception ex) when (ex is InvalidCastException or OverflowException or ArgumentOutOfRangeException or NotSupportedException)
        {
            return new UnreadableValue(reader.GetDataTypeName(i));
        }
    }

    /// <summary>
    /// Maps a server error to a failure event. Npgsql reports a statement cancelled through
    /// <see cref="CancelAsync"/> as an OperationCanceledException wrapping the server error;
    /// that is a query outcome. Cancellation of the caller's token is not, and propagates.
    /// </summary>
    private static QueryFailed? TryToFailure(Exception ex, CancellationToken ct)
    {
        var server = ex as PostgresException
            ?? (ex is OperationCanceledException && !ct.IsCancellationRequested
                ? ex.InnerException as PostgresException
                : null);

        return server is null
            ? null
            : new QueryFailed(server.MessageText, server.SqlState, server.Position > 0 ? server.Position : null);
    }
}
