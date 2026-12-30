using BeharDB.Providers.Abstractions;
using BeharDB.Storage;

namespace BeharDB.Core;

/// <summary>
/// Saved connections and the way to open them. Profiles live in the profile store,
/// passwords in the secret store; they are joined only at the moment of connecting.
/// </summary>
public sealed class ConnectionManager
{
    private readonly IConnectionProfileStore _profiles;
    private readonly ISecretStore _secrets;

    public ConnectionManager(ProviderRegistry providers, IConnectionProfileStore profiles, ISecretStore secrets)
    {
        Providers = providers;
        _profiles = profiles;
        _secrets = secrets;
    }

    public ProviderRegistry Providers { get; }

    /// <summary>Saved profiles, without passwords.</summary>
    /// <summary>The profiles in the order the user gave them: by position, then by name.</summary>
    public IReadOnlyList<ConnectionProfile> GetProfiles() =>
        _profiles.Load().OrderBy(p => p.Position).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    public string? GetPassword(ConnectionProfile profile) => _secrets.Get(SecretKey(profile));

    /// <summary>
    /// Adds or replaces a profile. An empty password removes the stored one. A profile keeps its place
    /// in the list, and a new one goes last; only <see cref="SaveOrder"/> moves them.
    /// </summary>
    public void Save(ConnectionProfile profile)
    {
        var all = _profiles.Load().ToList();
        int index = all.FindIndex(p => p.Id == profile.Id);
        if (index >= 0)
        {
            all[index] = profile with { Position = all[index].Position };
        }
        else
        {
            all.Add(profile with { Position = all.Count == 0 ? 0 : all.Max(p => p.Position) + 1 });
        }
        _profiles.Save(all);

        if (string.IsNullOrEmpty(profile.Password))
        {
            _secrets.Remove(SecretKey(profile));
        }
        else
        {
            _secrets.Set(SecretKey(profile), profile.Password);
        }
    }

    /// <summary>Puts the profiles in this order, first to last. Profiles not named keep their place.</summary>
    public void SaveOrder(IReadOnlyList<Guid> ids)
    {
        var order = ids.ToList();
        _profiles.Save(_profiles.Load().Select(p => order.IndexOf(p.Id) is var i and >= 0 ? p with { Position = i + 1 } : p));
    }

    public void Delete(ConnectionProfile profile)
    {
        _profiles.Save(_profiles.Load().Where(p => p.Id != profile.Id));
        _secrets.Remove(SecretKey(profile));
    }

    /// <summary>
    /// Opens a session for a saved profile, using its stored password. That of a read-only profile refuses changes.
    /// </summary>
    public async Task<IDbSession> OpenSessionAsync(ConnectionProfile profile, CancellationToken ct = default)
    {
        var session = await Providers.Get(profile.ProviderId).OpenSessionAsync(profile with { Password = GetPassword(profile) }, ct);
        return profile.ReadOnly ? new ReadOnlySession(session) : session;
    }

    /// <summary>Tests a profile exactly as given, for example while it is being edited.</summary>
    public Task<ServerInfo> TestAsync(ConnectionProfile profile, CancellationToken ct = default) =>
        Providers.Get(profile.ProviderId).TestConnectionAsync(profile, ct);

    /// <summary>The backup support of a profile's engine, or null when it has none.</summary>
    public IBackupProvider? GetBackupProvider(ConnectionProfile profile) =>
        Providers.Get(profile.ProviderId) as IBackupProvider;

    /// <summary>Backs up a saved profile's database, using its stored password.</summary>
    public Task BackupAsync(ConnectionProfile profile, BackupRequest request, IProgress<string>? progress = null, CancellationToken ct = default) =>
        RequireBackup(profile).BackupAsync(profile with { Password = GetPassword(profile) }, request, progress, ct);

    /// <summary>The schemas a backup of a saved profile's database can hold, using its stored password.</summary>
    public Task<IReadOnlyList<BackupSchema>> ListBackupSchemasAsync(ConnectionProfile profile, CancellationToken ct = default) =>
        RequireBackup(profile).ListSchemasAsync(profile with { Password = GetPassword(profile) }, ct);

    /// <summary>Restores into a database on a saved profile's server, using its stored password.</summary>
    public Task<RestoreResult> RestoreAsync(ConnectionProfile profile, RestoreRequest request, IProgress<string>? progress = null, CancellationToken ct = default) =>
        RequireBackup(RequireWritable(profile)).RestoreAsync(profile with { Password = GetPassword(profile) }, request, progress, ct);

    /// <summary>The database administration of a profile's engine, or null when it has none.</summary>
    public IDatabaseAdmin? GetDatabaseAdmin(ConnectionProfile profile) =>
        Providers.Get(profile.ProviderId) as IDatabaseAdmin;

    /// <summary>The databases on a saved profile's server, using its stored password.</summary>
    public Task<IReadOnlyList<string>> ListDatabasesAsync(ConnectionProfile profile, CancellationToken ct = default) =>
        RequireAdmin(profile).ListDatabasesAsync(profile with { Password = GetPassword(profile) }, ct);

    /// <summary>Creates an empty database on a saved profile's server, using its stored password.</summary>
    public Task CreateDatabaseAsync(ConnectionProfile profile, string database, CancellationToken ct = default) =>
        RequireAdmin(RequireWritable(profile)).CreateDatabaseAsync(profile with { Password = GetPassword(profile) }, database, ct);

    /// <summary>Deletes a database on a saved profile's server, using its stored password.</summary>
    public Task DropDatabaseAsync(ConnectionProfile profile, string database, CancellationToken ct = default) =>
        RequireAdmin(RequireWritable(profile)).DropDatabaseAsync(profile with { Password = GetPassword(profile) }, database, ct);

    private static ConnectionProfile RequireWritable(ConnectionProfile profile) =>
        profile.ReadOnly ? throw new InvalidOperationException($"The connection {profile.Name} is read-only.") : profile;

    private IDatabaseAdmin RequireAdmin(ConnectionProfile profile) =>
        GetDatabaseAdmin(profile) ?? throw new NotSupportedException($"{Providers.Get(profile.ProviderId).DisplayName} cannot list, create or delete databases.");

    private IBackupProvider RequireBackup(ConnectionProfile profile) =>
        GetBackupProvider(profile) ?? throw new NotSupportedException($"{Providers.Get(profile.ProviderId).DisplayName} has no backup.");

    private static string SecretKey(ConnectionProfile profile) => $"connection/{profile.Id:N}/password";
}
