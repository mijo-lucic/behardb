using BeharDB.Providers.Abstractions;
using Npgsql;
using NpgsqlTypes;

namespace BeharDB.Providers.PostgreSql;

internal sealed class PostgreSqlTableWriter(NpgsqlConnection connection) : ITableWriter
{
    private const string Conflict =
        "The row is no longer as it was loaded: it was changed or deleted in the meantime. Refresh to see its current values.";

    private static readonly PostgreSqlDialect Dialect = PostgreSqlDialect.Instance;

    public async Task<SaveFailure?> SaveAsync(TableChanges changes, CancellationToken ct = default)
    {
        string table = Dialect.QuoteTable(changes.Schema, changes.Name);

        // Every return and exception before the commit rolls back when this is disposed.
        await using var transaction = await connection.BeginTransactionAsync(ct);

        // Deletes first and inserts last, so that a new row can take the key of a deleted one.
        foreach (var (index, change) in changes.Rows.Index().OrderBy(row => OrderOf(row.Item)))
        {
            await using var command = BuildCommand(table, change);
            int affected;
            try
            {
                affected = await command.ExecuteNonQueryAsync(ct);
            }
            catch (PostgresException ex) when (IsStatementError(ex) && !ct.IsCancellationRequested)
            {
                return ToFailure(index, ex);
            }

            // An insert may rightly report no row, when a trigger stores it in another table.
            if (affected != 1 && change is not RowInsert)
            {
                return new SaveFailure(index, Conflict, null);
            }
        }

        ct.ThrowIfCancellationRequested();
        try
        {
            // Not cancellable: a commit that is interrupted leaves open whether it happened.
            await transaction.CommitAsync(CancellationToken.None);
            return null;
        }
        catch (PostgresException ex) when (IsStatementError(ex))
        {
            return ToFailure(null, ex); // for example a deferred constraint
        }
        catch (Exception ex)
        {
            throw new SaveOutcomeUnknownException(ex);
        }
    }

    private static int OrderOf(RowChange change) => change switch
    {
        RowDelete => 0,
        RowUpdate => 1,
        _ => 2,
    };

    /// <summary>False when the server closed the connection, which is not the fault of one row.</summary>
    private static bool IsStatementError(PostgresException ex) => ex.InvariantSeverity == "ERROR";

    private static SaveFailure ToFailure(int? index, PostgresException ex) =>
        new(index, string.IsNullOrEmpty(ex.Detail) ? ex.MessageText : $"{ex.MessageText}\n{ex.Detail}", ex.SqlState);

    private NpgsqlCommand BuildCommand(string table, RowChange change)
    {
        // No timeout: a save may wait for another session's lock, and the user can cancel it.
        var command = new NpgsqlCommand { Connection = connection, CommandTimeout = 0 };
        command.CommandText = change switch
        {
            RowInsert { Values.Count: 0 } => $"insert into {table} default values",
            RowInsert insert =>
                $"insert into {table} ({string.Join(", ", insert.Values.Select(v => Dialect.QuoteIdentifier(v.Column)))})"
                + $" values ({string.Join(", ", insert.Values.Select(v => AddParameter(command, v.Text)))})",
            RowUpdate update =>
                $"update {table} set {string.Join(", ", update.Values.Select(v => $"{Dialect.QuoteIdentifier(v.Column)} = {AddParameter(command, v.Text)}"))}"
                + $" where {string.Join(" and ", update.Key.Concat(update.Expected).Select(v => Matches(command, v)))}",
            RowDelete delete => $"delete from {table} where {string.Join(" and ", delete.Key.Select(v => Matches(command, v)))}",
            _ => throw new NotSupportedException($"Unknown change {change.GetType().Name}."),
        };
        return command;
    }

    private static string Matches(NpgsqlCommand command, LoadedValue loaded)
    {
        string column = Dialect.QuoteIdentifier(loaded.Column.Name);
        if (loaded.Value is null)
        {
            return $"{column} is null";
        }

        string text = Dialect.FormatForEdit(loaded.Column, loaded.Value)
            ?? throw new ArgumentException($"The value of {loaded.Column.Name} cannot be compared.");
        // These two types have no equality operator.
        string operand = loaded.Column.DataTypeName is "json" or "xml" ? $"{column}::text" : column;
        return $"{operand} = {AddParameter(command, text)}";
    }

    /// <summary>
    /// Sends the text without a type, so the server reads it as the type of the column. A cast in the
    /// statement would do so too, but silently cuts text that is too long for the column.
    /// </summary>
    private static string AddParameter(NpgsqlCommand command, string? text)
    {
        command.Parameters.Add(new NpgsqlParameter { Value = (object?)text ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Unknown });
        return $"${command.Parameters.Count}";
    }
}
