using BeharDB.Providers.Abstractions;
using Npgsql;

namespace BeharDB.Providers.PostgreSql;

/// <summary>Listing, creating and deleting the databases of a server.</summary>
internal static class PostgreSqlDatabases
{
    /// <summary>invalid_catalog_name: the database of the connection string does not exist.</summary>
    private const string NoSuchDatabase = "3D000";

    /// <summary>The database to connect to while another is deleted or created: never that one.</summary>
    internal static string MaintenanceDatabase(string database) => database == "postgres" ? "template1" : "postgres";

    public static async Task<IReadOnlyList<string>> ListAsync(ConnectionProfile profile, CancellationToken ct)
    {
        const string sql =
            "select datname from pg_database " +
            "where datallowconn and not datistemplate and has_database_privilege(datname, 'CONNECT') " +
            "order by datname";
        try
        {
            return await QueryNamesAsync(profile, sql, ct);
        }
        catch (PostgresException ex) when (ex.SqlState == NoSuchDatabase)
        {
            // The connection's own database was deleted; the others are still there to list.
            return await QueryNamesAsync(profile with { Database = MaintenanceDatabase(profile.Database ?? "") }, sql, ct);
        }
    }

    public static async Task DropAsync(ConnectionProfile profile, string database, CancellationToken ct)
    {
        await using var connection = await OpenMaintenanceAsync(profile, database, ct);
        await DropAsync(connection, database, ct);
    }

    public static async Task CreateAsync(ConnectionProfile profile, string database, CancellationToken ct)
    {
        await using var connection = await OpenMaintenanceAsync(profile, database, ct);
        await CreateAsync(connection, database, ct);
    }

    /// <summary>Deletes the database if it exists, then creates it empty.</summary>
    public static async Task RecreateAsync(ConnectionProfile profile, string database, IProgress<string>? progress, CancellationToken ct)
    {
        await using var connection = await OpenMaintenanceAsync(profile, database, ct);
        progress?.Report($"Deleting the database {database}…");
        await DropAsync(connection, database, ct);
        progress?.Report($"Creating the database {database}…");
        await CreateAsync(connection, database, ct);
    }

    /// <summary>Creates the database unless it exists. Returns true when it was created.</summary>
    public static async Task<bool> EnsureAsync(ConnectionProfile profile, string database, IProgress<string>? progress, CancellationToken ct)
    {
        await using var connection = await OpenMaintenanceAsync(profile, database, ct);
        await using (var exists = new NpgsqlCommand("select 1 from pg_database where datname = $1", connection))
        {
            exists.Parameters.Add(new NpgsqlParameter { Value = database });
            if (await exists.ExecuteScalarAsync(ct) is not null)
            {
                return false;
            }
        }
        progress?.Report($"Creating the database {database}…");
        await CreateAsync(connection, database, ct);
        return true;
    }

    /// <summary>
    /// Drops the public schema of a database when nothing is in it, as in a database just created. A schema
    /// that holds anything, for example because the template database had objects in it, stays.
    /// </summary>
    public static async Task DropEmptyPublicSchemaAsync(ConnectionProfile profile, string database, CancellationToken ct)
    {
        var builder = new NpgsqlConnectionStringBuilder(PostgreSqlProvider.BuildConnectionString(profile with { Database = database }))
        {
            Pooling = false,
        };
        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync(ct);
        try
        {
            // Without cascade the server refuses when anything depends on the schema.
            await ExecuteAsync(connection, "drop schema if exists public", ct);
        }
        catch (PostgresException)
        {
            // Not empty, or not ours to drop: restore as before and let the backup's statement report it.
        }
    }

    private static async Task DropAsync(NpgsqlConnection connection, string database, CancellationToken ct)
    {
        string name = Quote(database);
        try
        {
            if (connection.PostgreSqlVersion.Major >= 13)
            {
                await ExecuteAsync(connection, $"drop database if exists {name} with (force)", ct);
                return;
            }
            await using (var terminate = new NpgsqlCommand(
                "select pg_terminate_backend(pid) from pg_stat_activity where datname = $1 and pid <> pg_backend_pid()", connection))
            {
                terminate.Parameters.Add(new NpgsqlParameter { Value = database });
                await terminate.ExecuteNonQueryAsync(ct);
            }
            await ExecuteAsync(connection, $"drop database if exists {name}", ct);
        }
        catch (PostgresException ex)
        {
            throw new InvalidOperationException($"Could not delete the database {database}: {ex.MessageText}", ex);
        }
    }

    private static async Task CreateAsync(NpgsqlConnection connection, string database, CancellationToken ct)
    {
        try
        {
            await ExecuteAsync(connection, $"create database {Quote(database)}", ct);
        }
        catch (PostgresException ex)
        {
            throw new InvalidOperationException($"Could not create the database {database}: {ex.MessageText}", ex);
        }
    }

    private static async Task<NpgsqlConnection> OpenMaintenanceAsync(ConnectionProfile profile, string database, CancellationToken ct)
    {
        var builder = new NpgsqlConnectionStringBuilder(
            PostgreSqlProvider.BuildConnectionString(profile with { Database = MaintenanceDatabase(database) }))
        {
            // A connection of its own: it must not come back from a pool to a database that is gone.
            Pooling = false,
        };
        var connection = new NpgsqlConnection(builder.ConnectionString);
        try
        {
            await connection.OpenAsync(ct);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private static async Task<IReadOnlyList<string>> QueryNamesAsync(ConnectionProfile profile, string sql, CancellationToken ct)
    {
        await using var dataSource = NpgsqlDataSource.Create(PostgreSqlProvider.BuildConnectionString(profile));
        await using var command = dataSource.CreateCommand(sql);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var names = new List<string>();
        while (await reader.ReadAsync(ct))
        {
            names.Add(reader.GetString(0));
        }
        return names;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static string Quote(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";
}
