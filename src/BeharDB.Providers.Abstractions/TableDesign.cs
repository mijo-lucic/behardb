using System.Collections.Immutable;

namespace BeharDB.Providers.Abstractions;

/// <summary>Optional, separate from the lightweight metadata used to browse and edit rows.</summary>
public interface ITableDesignProvider
{
    IReadOnlyList<string> ColumnTypes { get; }

    /// <summary>A null table name loads the target schema for a new table.</summary>
    Task<TableStructure> ReadStructureAsync(ConnectionProfile profile, string schema, string? table, CancellationToken ct = default);

    TableChangePlan PlanChanges(TableStructure baseline, TableDraft draft);

    /// <summary>Apply exactly the reviewed steps on a dedicated connection. Throw on failure.</summary>
    Task ApplyChangesAsync(ConnectionProfile profile, TableChangePlan plan, CancellationToken ct = default);
}

public sealed record DesignTarget(
    string Database, uint DatabaseId, string Role, string Schema, uint SchemaId, int IdentifierBytes);

public sealed record TableStructure(
    DesignTarget Target, string? Name, uint RelationId, string? Owner, string? InspectionReason,
    ImmutableArray<StructureColumn> Columns, ImmutableArray<StructureConstraint> Constraints,
    ImmutableArray<string> Dependencies)
{
    public bool IsNew => Name is null;

    public TableDraft ToDraft() => new(Name ?? "", [.. Columns.Select(c => new DraftColumn(c.Id, c.Name, c.Type,
        c.Nullable, c.PrimaryKeyPosition > 0))]);

    public bool Matches(TableStructure other) =>
        Target == other.Target && RelationId == other.RelationId && Name == other.Name && Owner == other.Owner
        && InspectionReason == other.InspectionReason && Columns.SequenceEqual(other.Columns)
        && Constraints.SequenceEqual(other.Constraints) && Dependencies.SequenceEqual(other.Dependencies);
}

public sealed record StructureColumn(int Id, string Name, string Type, bool Nullable, int PrimaryKeyPosition,
    string? DefaultExpression, string? Generation, string? Comment);

public sealed record StructureConstraint(uint Id, string Name, string Definition, bool Validated);

/// <summary>Existing columns have stable IDs. New columns have no server ID yet.</summary>
public sealed record DraftColumn(int? Id, string Name, string Type, bool Nullable = true,
    bool PrimaryKey = false, bool Unique = false, bool Identity = false, string? DefaultLiteral = null);

public sealed record TableDraft(string Name, ImmutableArray<DraftColumn> Columns);

public sealed record ChangeStep(string Description, string Sql);

public sealed record TableChangePlan(TableStructure Baseline, TableDraft Draft, ImmutableArray<ChangeStep> Steps)
{
    public string Sql => string.Join(Environment.NewLine, Steps.Select(s => s.Sql + ";"));
}

public sealed class StructureConflictException() : InvalidOperationException(
    "The database structure or target changed. Reload the design before applying changes.");
