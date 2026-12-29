using BeharDB.Providers.Abstractions;
using Testcontainers.PostgreSql;

namespace BeharDB.Providers.PostgreSql.Tests;

/// <summary>
/// Starts one throwaway PostgreSQL container for all integration tests. Needs Docker.
/// Set BEHARDB_TEST_PG_IMAGE to test another server version, for example postgres:13-alpine.
/// </summary>
public sealed class PostgreSqlFixture : IAsyncLifetime
{
    private const string User = "behardb";
    private const string Secret = "behardb-test";

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder(
            Environment.GetEnvironmentVariable("BEHARDB_TEST_PG_IMAGE") ?? "postgres:18-alpine")
        .WithDatabase("behardb_test")
        .WithUsername(User)
        .WithPassword(Secret)
        .Build();

    public PostgreSqlProvider Provider { get; } = new();

    public ConnectionProfile Profile { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        Profile = new ConnectionProfile
        {
            Name = "integration",
            ProviderId = Provider.Id,
            Host = _container.Hostname,
            Port = _container.GetMappedPublicPort(PostgreSqlBuilder.PostgreSqlPort),
            Database = "behardb_test",
            Username = User,
            Password = Secret,
        };
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    public Task<IDbSession> OpenSessionAsync() => Provider.OpenSessionAsync(Profile);
}

[CollectionDefinition(Name)]
public sealed class PostgreSqlCollection : ICollectionFixture<PostgreSqlFixture>
{
    public const string Name = "postgres";
}

internal static class QueryExecutorExtensions
{
    public static async Task<List<QueryEvent>> RunAsync(
        this IQueryExecutor executor, string sql, ExecuteOptions? options = null)
    {
        var events = new List<QueryEvent>();
        await foreach (var e in executor.ExecuteAsync(new SqlStatement(sql), options))
        {
            events.Add(e);
        }
        return events;
    }
}
