using BeharDB.Providers.Abstractions;
using BeharDB.Storage;

namespace BeharDB.Providers.ContractTests;

/// <summary>
/// An in-memory provider for tests of the core and the UI. Its object tree is a
/// dictionary from parent name ("" for the top level) to children.
/// </summary>
public sealed class FakeDatabaseProvider(string id = "fake") : IDatabaseProvider, IBackupProvider, IDatabaseAdmin
{
    public string Id => id;
    public string DisplayName => "Fake";
    public ProviderCapabilities Capabilities { get; set; } = ProviderCapabilities.Schemas;

    /// <summary>What a diagram of each schema shows; a schema not here has no tables.</summary>
    public Dictionary<string, SchemaDiagram> Diagrams { get; } = [];

    /// <summary>When set, reading a diagram waits for it, so a test can act while it loads.</summary>
    public Task? DiagramGate { get; set; }
    public ISqlDialect Dialect { get; set; } = new FakeDialect();

    /// <summary>
    /// What running a statement yields. The token is cancelled when the session's
    /// CancelAsync is called, so a script can model a long statement being cancelled.
    /// </summary>
    public Func<SqlStatement, CancellationToken, IAsyncEnumerable<QueryEvent>>? Execute { get; set; }

    /// <summary>Statements run so far, in order.</summary>
    public List<string> Executed { get; } = [];

    /// <summary>The options of the last statement.</summary>
    public ExecuteOptions? LastOptions { get; private set; }

    public int CancelCount { get; private set; }

    public Dictionary<string, IReadOnlyList<DbObjectNode>> Tree { get; } = new();

    public IReadOnlyList<string> SearchPath { get; set; } = ["public"];
    public Dictionary<(string Schema, string Table), string[]> CompletionColumns { get; } = new();
    public List<CompletionFunction> Functions { get; } = [];
    public int FunctionReads { get; private set; }
    public int CatalogReads { get; private set; }
    public Func<CancellationToken, Task>? BeforeCatalogRead { get; set; }

    private async Task ReadCatalogAsync(CancellationToken ct)
    {
        CatalogReads++;
        if (BeforeCatalogRead != null) await BeforeCatalogRead(ct);
    }

    /// <summary>Primary key columns by table name; tables not listed have none.</summary>
    public Dictionary<string, IReadOnlyList<string>> PrimaryKeys { get; } = new();

    /// <summary>Columns by table name; tables not listed have none, so their cells cannot be edited.</summary>
    public Dictionary<string, IReadOnlyList<TableColumn>> Columns { get; } = new();

    /// <summary>Foreign keys by table name; tables not listed have none.</summary>
    public Dictionary<string, IReadOnlyList<ForeignKey>> ForeignKeys { get; } = new();

    /// <summary>What saving does. The default saves everything.</summary>
    public Func<TableChanges, CancellationToken, Task<SaveFailure?>>? Save { get; set; }

    /// <summary>The changes passed to the writer so far, in order.</summary>
    public List<TableChanges> Saves { get; } = [];

    /// <summary>When set, opening waits for it, so a test can act while connecting.</summary>
    public Task? OpenGate { get; set; }

    /// <summary>When set, opening or testing a connection throws it.</summary>
    public Exception? FailWith { get; set; }

    /// <summary>The profile last passed in, password included.</summary>
    public ConnectionProfile? LastProfile { get; private set; }

    public int OpenCount { get; private set; }

    public int DisposeCount { get; private set; }

    public async Task<IDbSession> OpenSessionAsync(ConnectionProfile profile, CancellationToken ct = default)
    {
        LastProfile = profile;
        if (OpenGate is not null)
        {
            await OpenGate.WaitAsync(ct);
        }
        if (FailWith is not null)
        {
            throw FailWith;
        }
        OpenCount++;
        return new Session(this);
    }

    public Task<ServerInfo> TestConnectionAsync(ConnectionProfile profile, CancellationToken ct = default)
    {
        LastProfile = profile;
        return FailWith is not null
            ? Task.FromException<ServerInfo>(FailWith)
            : Task.FromResult(new ServerInfo("Fake", "1.0"));
    }

    /// <summary>The backup requests so far, with the profile they were made for.</summary>
    public List<(ConnectionProfile Profile, BackupRequest Request)> Backups { get; } = [];

    /// <summary>The restore requests so far, with the profile they were made for.</summary>
    public List<(ConnectionProfile Profile, RestoreRequest Request)> Restores { get; } = [];

    /// <summary>What restoring returns. The default restores without errors.</summary>
    public RestoreResult RestoreResult { get; set; } = new(0, null);

    public string FileExtension(BackupFormat format) => format == BackupFormat.Archive ? ".backup" : ".sql";

    public string? FindToolsDirectory() => @"C:\fake\bin";

    /// <summary>The schemas a backup can hold. None by default, as for an engine without schemas.</summary>
    public List<BackupSchema> BackupSchemas { get; } = [];

    public Task<IReadOnlyList<BackupSchema>> ListSchemasAsync(ConnectionProfile profile, CancellationToken ct = default) =>
        FailWith is not null ? Task.FromException<IReadOnlyList<BackupSchema>>(FailWith) : Task.FromResult<IReadOnlyList<BackupSchema>>([.. BackupSchemas]);

    /// <summary>Writes a small file at the requested path, or throws <see cref="FailWith"/>.</summary>
    public async Task BackupAsync(ConnectionProfile profile, BackupRequest request, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        Backups.Add((profile, request));
        if (FailWith is not null)
        {
            throw FailWith;
        }
        progress?.Report("dumping");
        await File.WriteAllTextAsync(request.FilePath, "backup", ct);
    }

    public Task<RestoreResult> RestoreAsync(ConnectionProfile profile, RestoreRequest request, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        Restores.Add((profile, request));
        return FailWith is not null ? Task.FromException<RestoreResult>(FailWith) : Task.FromResult(RestoreResult);
    }

    /// <summary>The databases of the server, as listed.</summary>
    public List<string> Databases { get; } = ["app", "postgres"];

    /// <summary>The databases deleted so far, with the profile they were deleted with.</summary>
    public List<(ConnectionProfile Profile, string Database)> Dropped { get; } = [];

    public Task<IReadOnlyList<string>> ListDatabasesAsync(ConnectionProfile profile, CancellationToken ct = default) =>
        FailWith is not null
            ? Task.FromException<IReadOnlyList<string>>(FailWith)
            : Task.FromResult<IReadOnlyList<string>>(Databases.Order().ToList());

    public Task CreateDatabaseAsync(ConnectionProfile profile, string database, CancellationToken ct = default)
    {
        if (FailWith is not null)
        {
            return Task.FromException(FailWith);
        }
        if (Databases.Contains(database))
        {
            return Task.FromException(new InvalidOperationException($"Could not create the database {database}: database \"{database}\" already exists"));
        }
        Databases.Add(database);
        return Task.CompletedTask;
    }

    public Task DropDatabaseAsync(ConnectionProfile profile, string database, CancellationToken ct = default)
    {
        if (FailWith is not null)
        {
            return Task.FromException(FailWith);
        }
        Dropped.Add((profile, database));
        Databases.Remove(database);
        return Task.CompletedTask;
    }

    private sealed class Session(FakeDatabaseProvider owner) : IDbSession, ICompletionMetadata, IDiagramMetadata, IQueryExecutor, ITableWriter
    {
        public async Task<SchemaDiagram> GetSchemaDiagramAsync(string schema, CancellationToken ct = default)
        {
            if (owner.DiagramGate is not null)
            {
                await owner.DiagramGate.WaitAsync(ct);
            }
            if (owner.FailWith is not null)
            {
                throw owner.FailWith;
            }
            return owner.Diagrams.GetValueOrDefault(schema) ?? new SchemaDiagram(schema, [], []);
        }

        private CancellationTokenSource _cancel = new();

        public IQueryExecutor Queries => this;

        public async IAsyncEnumerable<QueryEvent> ExecuteAsync(
            SqlStatement statement,
            ExecuteOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            owner.Executed.Add(statement.Text);
            owner.LastOptions = options;
            _cancel = new CancellationTokenSource();
            if (owner.Execute is null)
            {
                yield return new StatementCompleted(0, TimeSpan.Zero);
                yield break;
            }

            await foreach (var e in owner.Execute(statement, _cancel.Token))
            {
                yield return e;
            }
        }

        public Task CancelAsync()
        {
            owner.CancelCount++;
            _cancel.Cancel();
            return Task.CompletedTask;
        }

        public IMetadataReader Metadata => this;

        public async Task<IReadOnlyList<DbObjectNode>> GetChildrenAsync(DbObjectNode? parent, CancellationToken ct = default)
        {
            await owner.ReadCatalogAsync(ct);
            return owner.Tree.GetValueOrDefault(parent?.Name ?? "", []);
        }

        public Task<IReadOnlyList<CompletionFunction>> GetCompletionFunctionsAsync(string? schema, CancellationToken ct)
        {
            owner.FunctionReads++;
            return Task.FromResult<IReadOnlyList<CompletionFunction>>(owner.Functions
                .Where(f => schema == null ? owner.SearchPath.Contains(f.Schema!) : schema == f.Schema).ToList());
        }

        public async Task<IReadOnlyList<string>> GetSearchPathAsync(CancellationToken ct)
        {
            await owner.ReadCatalogAsync(ct);
            return owner.SearchPath;
        }

        public async Task<IReadOnlyList<string>> GetCompletionColumnsAsync(DbObjectNode relation, CancellationToken ct)
        {
            await owner.ReadCatalogAsync(ct);
            return owner.CompletionColumns.GetValueOrDefault((relation.Schema!, relation.Name), []);
        }

        public Task<IReadOnlyList<string>> GetPrimaryKeyAsync(DbObjectNode table, CancellationToken ct = default) =>
            Task.FromResult(owner.PrimaryKeys.GetValueOrDefault(table.Name, []));

        public Task<IReadOnlyList<TableColumn>> GetColumnsAsync(DbObjectNode table, CancellationToken ct = default) =>
            Task.FromResult(owner.Columns.GetValueOrDefault(table.Name, []));

        public Task<IReadOnlyList<ForeignKey>> GetForeignKeysAsync(DbObjectNode table, CancellationToken ct = default) =>
            Task.FromResult(owner.ForeignKeys.GetValueOrDefault(table.Name, []));

        public ITableWriter Writer => this;

        public Task<SaveFailure?> SaveAsync(TableChanges changes, CancellationToken ct = default)
        {
            owner.Saves.Add(changes);
            return owner.Save?.Invoke(changes, ct) ?? Task.FromResult<SaveFailure?>(null);
        }

        public ValueTask DisposeAsync()
        {
            owner.DisposeCount++;
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>Splits on every semicolon and quotes with square brackets; enough for tests.</summary>
public sealed class FakeDialect : ISqlDialect
{
    public string QuoteIdentifier(string name) => $"[{name}]";

    public IReadOnlyList<SqlStatement> SplitStatements(string script) =>
        script.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(text => new SqlStatement(text))
            .ToList();

    public SqlStatement BuildPageQuery(TablePageRequest request) =>
        new($"page {(request.Query is null ? $"{request.Schema}.{request.Name}" : $"({request.Query})")}{(request.Filter is null ? "" : $" where {request.Filter}")} order [{string.Join(",", request.OrderBy.Select(c => c.Name + (c.Descending ? " desc" : "")))}] limit {request.Limit} offset {request.Offset}");

    public string BuildTableQuery(TablePageRequest request) =>
        $"table {request.Schema}.{request.Name}{(request.Filter is null ? "" : $" where {request.Filter}")} order [{string.Join(",", request.OrderBy.Select(c => c.Name + (c.Descending ? " desc" : "")))}]";

    public string BuildFilter(IReadOnlyList<(string Column, string Text)> values) =>
        string.Join(" and ", values.Select(v => $"{v.Column} = '{v.Text}'"));

    /// <summary>Byte arrays stand for the values that can only be viewed.</summary>
    public string? FormatForEdit(ColumnInfo column, object value) =>
        value is byte[] ? null : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);

    public bool AcceptsEmptyText(ColumnInfo column) => column.ClrType == typeof(string);
}

public sealed class InMemoryProfileStore : IConnectionProfileStore
{
    private List<ConnectionProfile> _profiles = [];

    public IReadOnlyList<ConnectionProfile> Load() => _profiles.ToList();

    public void Save(IEnumerable<ConnectionProfile> profiles) =>
        _profiles = profiles.Select(p => p with { Password = null }).ToList();
}

public sealed class InMemorySecretStore : ISecretStore
{
    public Dictionary<string, string> Values { get; } = new();

    public string? Get(string key) => Values.GetValueOrDefault(key);

    public void Set(string key, string value) => Values[key] = value;

    public void Remove(string key) => Values.Remove(key);
}
