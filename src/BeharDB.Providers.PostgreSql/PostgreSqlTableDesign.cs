using System.Data;
using BeharDB.Providers.Abstractions;
using Npgsql;

namespace BeharDB.Providers.PostgreSql;

public sealed partial class PostgreSqlProvider
{
    public IReadOnlyList<string> ColumnTypes => PostgreSqlType.Names;

    public IReadOnlyList<string> DefaultExpressions => PostgreSqlTablePlanner.Expressions;

    public TableChangePlan PlanChanges(TableStructure baseline, TableDraft draft) =>
        PostgreSqlTablePlanner.Plan(baseline, draft);

    public Task<TableStructure> ReadStructureAsync(ConnectionProfile profile, string schema, string? table,
        CancellationToken ct = default) =>
        ReadAsync(profile, connection => PostgreSqlStructureReader.ReadAsync(connection, schema, table, ct), ct);

    public Task<DesignChoices> ReadChoicesAsync(ConnectionProfile profile, CancellationToken ct = default) =>
        ReadAsync(profile, connection => PostgreSqlStructureReader.ReadChoicesAsync(connection, ct), ct);

    private static async Task<T> ReadAsync<T>(ConnectionProfile profile, Func<NpgsqlConnection, Task<T>> read, CancellationToken ct)
    {
        await using var connection = DesignConnection(profile);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await ExecuteAsync(connection, "SET TRANSACTION READ ONLY", ct);
        await ExecuteAsync(connection, "SET LOCAL search_path = pg_catalog, pg_temp", ct);
        var result = await read(connection);
        await transaction.RollbackAsync(ct);
        return result;
    }

    public async Task ApplyChangesAsync(ConnectionProfile profile, TableChangePlan plan, CancellationToken ct = default)
    {
        if (profile.ReadOnly) throw new InvalidOperationException("This connection is read-only.");
        var before = plan.Baseline;
        if (plan.Steps.IsEmpty || !PlanChanges(before, plan.Draft).Steps.SequenceEqual(plan.Steps))
            throw new InvalidOperationException("Review the current changes before applying.");

        await using var connection = DesignConnection(profile);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        string operation = "Check table structure";
        try
        {
            await ExecuteAsync(connection, "SET LOCAL search_path = pg_catalog, pg_temp", ct);
            await ExecuteAsync(connection, "SET LOCAL lock_timeout = '5s'", ct);
            await ExecuteAsync(connection, $"SET LOCAL statement_timeout = '{StatementLimit.TotalSeconds:0}s'", ct);
            string schema = before.Target.Schema;
            if (before.Name is { } name)
            {
                string table = PostgreSqlDialect.Instance.QuoteTable(schema, name);
                string mode = plan.Steps.Max(s => s.Lock) switch
                {
                    TableLock.ShareUpdateExclusive => "SHARE UPDATE EXCLUSIVE",
                    TableLock.ShareRowExclusive => "SHARE ROW EXCLUSIVE",
                    _ => "ACCESS EXCLUSIVE",
                };
                await ExecuteAsync(connection, $"LOCK TABLE ONLY {table} IN {mode} MODE", ct);
            }

            var actual = await PostgreSqlStructureReader.ReadAsync(connection, schema, before.Name, ct);
            if (!before.Matches(actual)) throw new StructureConflictException();
            foreach (var step in plan.Steps)
            {
                operation = step.Description;
                await ExecuteAsync(connection, step.Sql, ct);
            }

            operation = "Verify table structure";
            if (plan.Draft.Drop)
            {
                await using var command = new NpgsqlCommand("select exists (select from pg_class where oid = $1)", connection);
                command.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Oid, before.RelationId);
                if (await command.ExecuteScalarAsync(ct) is not false)
                    throw new InvalidOperationException("The table is still there. No changes were applied.");
            }
            else
            {
                var after = await PostgreSqlStructureReader.ReadAsync(connection, plan.Draft.Schema ?? schema, plan.Draft.Name, ct);
                if (PostgreSqlTablePlanner.FindDifference(plan, after) is { } difference)
                    throw new InvalidOperationException(
                        $"The result differs from the review in {difference}. No changes were applied.");
            }

            ct.ThrowIfCancellationRequested();
            operation = "Commit changes";
            try
            {
                await transaction.CommitAsync(CancellationToken.None);
            }
            catch (Exception ex) when (ex is not PostgresException { InvariantSeverity: "ERROR" })
            {
                throw new SaveOutcomeUnknownException(ex);
            }
        }
        catch (PostgresException ex) when (ex.SqlState == "42P01" && operation == "Check table structure")
        {
            throw new StructureConflictException();
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.DeadlockDetected)
        {
            throw new StructureLockedException(operation, ex);
        }
        catch (PostgresException ex)
        {
            string more = string.Concat(new[] { ex.Detail, ex.Hint }.Where(t => !string.IsNullOrEmpty(t)).Select(t => " " + t));
            throw new InvalidOperationException($"{operation} ({ex.SqlState}): {ex.MessageText}.{more} No changes were applied.", ex);
        }
    }

    // Rewriting or checking a large table takes a while, and the user can stop it.
    private static readonly TimeSpan StatementLimit = TimeSpan.FromMinutes(15);

    private static NpgsqlConnection DesignConnection(ConnectionProfile profile)
    {
        var options = new NpgsqlConnectionStringBuilder(BuildConnectionString(profile))
        {
            Pooling = false,
            Enlist = false,
        };
        if (options.Database != (profile.Database ?? "postgres") || options.Host != (profile.Host ?? "localhost")
            || options.Port != (profile.Port ?? 5432) || options.Username != profile.Username)
            throw new InvalidOperationException("Connection options override the selected table design target.");
        return new NpgsqlConnection(options.ConnectionString);
    }

    // A batch entry can contain only one statement. Never parse the preview back into commands.
    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using var batch = new NpgsqlBatch(connection) { Timeout = (int)StatementLimit.TotalSeconds + 5 };
        batch.BatchCommands.Add(new NpgsqlBatchCommand(sql));
        await batch.ExecuteNonQueryAsync(ct);
    }
}
