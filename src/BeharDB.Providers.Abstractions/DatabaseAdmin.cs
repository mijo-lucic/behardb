namespace BeharDB.Providers.Abstractions;

/// <summary>Optional part of a provider: lists the databases of a server and deletes them.</summary>
public interface IDatabaseAdmin
{
    /// <summary>The databases on the profile's server that its user may connect to, by name.</summary>
    Task<IReadOnlyList<string>> ListDatabasesAsync(ConnectionProfile profile, CancellationToken ct = default);

    /// <summary>Creates an empty database on the profile's server, owned by the profile's user.</summary>
    /// <exception cref="InvalidOperationException">The server refused, for example because the database exists.</exception>
    Task CreateDatabaseAsync(ConnectionProfile profile, string database, CancellationToken ct = default);

    /// <summary>Deletes a database on the profile's server with everything in it. Whoever is connected to it is disconnected.</summary>
    /// <exception cref="InvalidOperationException">The server refused, for example because the user does not own the database.</exception>
    Task DropDatabaseAsync(ConnectionProfile profile, string database, CancellationToken ct = default);
}
