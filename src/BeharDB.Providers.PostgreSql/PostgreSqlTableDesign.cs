using System.Data;
using BeharDB.Providers.Abstractions;
using Npgsql;

namespace BeharDB.Providers.PostgreSql;

public sealed partial class PostgreSqlProvider
{
    public IReadOnlyList<string> ColumnTypes => PostgreSqlTablePlanner.Types;

    public TableChangePlan PlanChanges(TableStructure baseline, TableDraft draft) =>
        PostgreSqlTablePlanner.Plan(baseline, draft);

    public async Task<TableStructure> ReadStructureAsync(ConnectionProfile profile, string schema, string? table,
        CancellationToken ct = default)
    {
        await using var connection = DesignConnection(profile);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await ExecuteAsync(connection, "SET TRANSACTION READ ONLY", ct);
        await ExecuteAsync(connection, "SET LOCAL search_path = pg_catalog, pg_temp", ct);
        var result = await PostgreSqlStructureReader.ReadAsync(connection, schema, table, ct);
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
            await ExecuteAsync(connection, "SET LOCAL statement_timeout = '30s'", ct);
            string schema = before.Target.Schema;
            if (before.Name is { } name)
            {
                string table = PostgreSqlDialect.Instance.QuoteTable(schema, name);
                await ExecuteAsync(connection, $"LOCK TABLE ONLY {table} IN ACCESS EXCLUSIVE MODE", ct);
            }

            var actual = await PostgreSqlStructureReader.ReadAsync(connection, schema, before.Name, ct);
            if (!before.Matches(actual)) throw new StructureConflictException();
            foreach (var step in plan.Steps)
            {
                operation = step.Description;
                await ExecuteAsync(connection, step.Sql, ct);
            }

            operation = "Verify table structure";
            var after = await PostgreSqlStructureReader.ReadAsync(connection, schema, plan.Draft.Name, ct);
            if (after.Target != before.Target || (!before.IsNew && after.RelationId != before.RelationId)
                || !after.Columns.Select(c => c.Name).SequenceEqual(plan.Draft.Columns.Select(c => c.Name)))
                throw new StructureConflictException();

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
        catch (PostgresException ex)
        {
            throw new InvalidOperationException($"{operation} ({ex.SqlState}): {ex.MessageText}", ex);
        }
    }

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
        await using var batch = new NpgsqlBatch(connection) { Timeout = 35 };
        batch.BatchCommands.Add(new NpgsqlBatchCommand(sql));
        await batch.ExecuteNonQueryAsync(ct);
    }
}
