using BeharDB.Providers.Abstractions;

namespace BeharDB.Core;

/// <summary>Coordinates design requests against the database pinned when the tab opened.</summary>
public sealed class TableDesigner(ConnectionManager manager, ConnectionProfile profile)
{
    private readonly ITableDesignProvider _provider = manager.Providers.Get(profile.ProviderId) as ITableDesignProvider
        ?? throw new NotSupportedException("This provider cannot design tables.");
    private int _applying;

    public IReadOnlyList<string> ColumnTypes => _provider.ColumnTypes;

    public IReadOnlyList<string> DefaultExpressions => _provider.DefaultExpressions;

    public Task<TableStructure> ReadAsync(string schema, string? table, CancellationToken ct = default) =>
        _provider.ReadStructureAsync(CurrentProfile(), schema, table, ct);

    public Task<DesignChoices> ReadChoicesAsync(CancellationToken ct = default) =>
        _provider.ReadChoicesAsync(CurrentProfile(), ct);

    public TableChangePlan Plan(TableStructure baseline, TableDraft draft) => _provider.PlanChanges(baseline, draft);

    public Task ApplyAsync(TableChangePlan plan, CancellationToken ct = default) => ApplyAsync(plan, new PlanApproval(), ct);

    /// <summary>Applies a plan once the user accepted what it asks to confirm.</summary>
    public async Task ApplyAsync(TableChangePlan plan, PlanApproval approval, CancellationToken ct = default)
    {
        if (profile.ReadOnly) throw new InvalidOperationException("This connection is read-only.");
        if (plan.Steps.IsEmpty) throw new InvalidOperationException("There are no changes to apply.");
        if (!approval.Covers(plan)) throw new InvalidOperationException("Confirm the effects of these changes before applying them.");
        if (Interlocked.Exchange(ref _applying, 1) != 0) throw new InvalidOperationException("Already applying changes.");
        try
        {
            await _provider.ApplyChangesAsync(CurrentProfile(), plan, ct);
        }
        finally
        {
            Volatile.Write(ref _applying, 0);
        }
    }

    private ConnectionProfile CurrentProfile()
    {
        var saved = manager.GetProfiles().SingleOrDefault(p => p.Id == profile.Id);
        if (saved is null || saved.ReadOnly != profile.ReadOnly || saved.ProviderId != profile.ProviderId
            || saved.Host != profile.Host || saved.Port != profile.Port || saved.Username != profile.Username
            || saved.Environment != profile.Environment || saved.ShowAllDatabases != profile.ShowAllDatabases
            || (!saved.ShowAllDatabases && saved.Database != profile.Database)
            || saved.Options.Count != profile.Options.Count
            || saved.Options.Any(o => !profile.Options.TryGetValue(o.Key, out var value) || value != o.Value))
        {
            throw new InvalidOperationException("The saved connection changed. Reopen the design from the object browser.");
        }
        return profile with { Password = manager.GetPassword(saved) };
    }
}
