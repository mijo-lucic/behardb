using BeharDB.Providers.Abstractions;

namespace BeharDB.Core;

/// <summary>
/// A session of a connection marked <see cref="ConnectionProfile.ReadOnly"/>. Every statement runs with
/// <see cref="ExecuteOptions.ReadOnly"/>, whatever the caller asks for, so the server refuses changes.
/// </summary>
internal sealed class ReadOnlySession(IDbSession inner) : IDbSession, IQueryExecutor, ITableWriter
{
    public IQueryExecutor Queries => this;

    public IMetadataReader Metadata => inner.Metadata;

    public ITableWriter Writer => this;

    public IAsyncEnumerable<QueryEvent> ExecuteAsync(
        SqlStatement statement, ExecuteOptions? options = null, CancellationToken ct = default) =>
        inner.Queries.ExecuteAsync(statement, (options ?? new ExecuteOptions()) with { ReadOnly = true }, ct);

    public Task CancelAsync() => inner.Queries.CancelAsync();

    public Task<SaveFailure?> SaveAsync(TableChanges changes, CancellationToken ct = default) =>
        Task.FromResult<SaveFailure?>(new SaveFailure(null, "The connection is read-only.", null));

    public ValueTask DisposeAsync() => inner.DisposeAsync();
}
