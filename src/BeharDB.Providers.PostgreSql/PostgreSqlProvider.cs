using BeharDB.Providers.Abstractions;
using Npgsql;

namespace BeharDB.Providers.PostgreSql;

public sealed class PostgreSqlProvider : IDatabaseProvider
{
    public string Id => "postgresql";

    public string DisplayName => "PostgreSQL";

    public ProviderCapabilities Capabilities =>
        ProviderCapabilities.Schemas
        | ProviderCapabilities.MultipleDatabases
        | ProviderCapabilities.ServerSideCancel
        | ProviderCapabilities.Sequences
        | ProviderCapabilities.Explain;

    public ISqlDialect Dialect => PostgreSqlDialect.Instance;

    public async Task<IDbSession> OpenSessionAsync(ConnectionProfile profile, CancellationToken ct = default)
    {
        var dataSource = NpgsqlDataSource.Create(BuildConnectionString(profile));
        try
        {
            var connection = await dataSource.OpenConnectionAsync(ct);
            return new PostgreSqlSession(dataSource, connection);
        }
        catch
        {
            await dataSource.DisposeAsync();
            throw;
        }
    }

    public async Task<ServerInfo> TestConnectionAsync(ConnectionProfile profile, CancellationToken ct = default)
    {
        await using var dataSource = NpgsqlDataSource.Create(BuildConnectionString(profile));
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        return new ServerInfo("PostgreSQL", connection.PostgreSqlVersion.ToString());
    }

    internal static string BuildConnectionString(ConnectionProfile profile)
    {
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = profile.Host ?? "localhost",
            Port = profile.Port ?? 5432,
            Database = profile.Database ?? "postgres",
            Username = profile.Username,
            Password = profile.Password,
            ApplicationName = "BeharDB",
        };

        foreach (var (key, value) in profile.Options)
        {
            builder[key] = value;
        }

        return builder.ConnectionString;
    }
}

internal sealed class PostgreSqlSession : IDbSession
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly NpgsqlConnection _connection;

    public PostgreSqlSession(NpgsqlDataSource dataSource, NpgsqlConnection connection)
    {
        _dataSource = dataSource;
        _connection = connection;
        Queries = new PostgreSqlQueryExecutor(connection);
        Metadata = new PostgreSqlMetadataReader(dataSource, connection);
        Writer = new PostgreSqlTableWriter(connection);
    }

    public IQueryExecutor Queries { get; }

    public IMetadataReader Metadata { get; }

    public ITableWriter Writer { get; }

    public async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync();
        await _dataSource.DisposeAsync();
    }
}
