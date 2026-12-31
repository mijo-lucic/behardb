using System.Collections.Immutable;

namespace BeharDB.Providers.Abstractions;

/// <summary>Optional, separate from the lightweight metadata used to browse and edit rows.</summary>
public interface ITableDesignProvider
{
    /// <summary>Suggestions. A type may also carry a length or precision, as in varchar(20).</summary>
    IReadOnlyList<string> ColumnTypes { get; }

    /// <summary>The expressions a designer may use as a default. Anything else is a literal or needs a query tab.</summary>
    IReadOnlyList<string> DefaultExpressions => [];

    /// <summary>A null table name loads the target schema for a new table.</summary>
    Task<TableStructure> ReadStructureAsync(ConnectionProfile profile, string schema, string? table, CancellationToken ct = default);

    /// <summary>The schemas and owners a table can be given to, and the keys a foreign key can refer to.</summary>
    Task<DesignChoices> ReadChoicesAsync(ConnectionProfile profile, CancellationToken ct = default) =>
        Task.FromResult(DesignChoices.Empty);

    TableChangePlan PlanChanges(TableStructure baseline, TableDraft draft);

    /// <summary>
    /// Apply exactly the reviewed steps on a dedicated connection. Throw on failure.
    /// The caller has checked the plan's confirmations.
    /// </summary>
    Task ApplyChangesAsync(ConnectionProfile profile, TableChangePlan plan, CancellationToken ct = default);
}

public sealed record DesignTarget(
    string Database, uint DatabaseId, string Role, string Schema, uint SchemaId, int IdentifierBytes);

public sealed record DesignChoices(ImmutableArray<string> Schemas, ImmutableArray<string> Owners,
    ImmutableArray<ForeignKeyTarget> Keys)
{
    public static DesignChoices Empty { get; } = new([], [], []);
}

public sealed record TableStructure(
    DesignTarget Target, string? Name, uint RelationId, string? Owner, string? InspectionReason,
    ImmutableArray<StructureColumn> Columns, ImmutableArray<StructureConstraint> Constraints,
    ImmutableArray<string> Dependencies)
{
    public string? Comment { get; init; }

    /// <summary>What goes with, or stands in the way of, removing the table or a part of it.</summary>
    public ImmutableArray<StructureDependent> Dependents { get; init; } = [];

    /// <summary>The server's estimate, or null when it has none. It changes by itself, so it is not part of a comparison.</summary>
    public long? EstimatedRows { get; init; }

    public bool IsNew => Name is null;

    public TableDraft ToDraft() => new(Name ?? "", [.. Columns.Select(c => new DraftColumn(c.Id, c.Name, c.Type,
        c.Nullable, c.PrimaryKeyPosition > 0, Identity: c.IsIdentity)
        {
            IdentityAlways = c.Generation == StructureColumn.IdentityAlways,
            DefaultExpression = c.DefaultExpression,
            Comment = c.Comment,
        })])
    {
        Comment = Comment,
        Constraints = [.. Constraints.Select(c => new DraftConstraint(c.Id, c.Name, c.Kind)
        {
            Timing = c.Timing,
            Validated = c.Validated,
        })],
    };

    public bool Matches(TableStructure other) =>
        Target == other.Target && RelationId == other.RelationId && Name == other.Name && Owner == other.Owner
        && InspectionReason == other.InspectionReason && Comment == other.Comment && Columns.SequenceEqual(other.Columns)
        && Constraints.SequenceEqual(other.Constraints) && Dependencies.SequenceEqual(other.Dependencies)
        && Dependents.SequenceEqual(other.Dependents);
}

public sealed record StructureColumn(int Id, string Name, string Type, bool Nullable, int PrimaryKeyPosition,
    string? DefaultExpression, string? Generation, string? Comment)
{
    public const string IdentityAlways = "Identity always";
    public const string IdentityByDefault = "Identity by default";

    public bool IsIdentity => Generation is IdentityAlways or IdentityByDefault;

    /// <summary>True for a computed column, whose <see cref="DefaultExpression"/> is what computes it.</summary>
    public bool IsComputed => Generation != null && !IsIdentity;
}

public enum ConstraintKind { PrimaryKey, Unique, ForeignKey, Check, NotNull, Other }

public enum ConstraintTiming { NotDeferrable, InitiallyImmediate, InitiallyDeferred }

public enum ReferentialAction { NoAction, Restrict, Cascade, SetNull, SetDefault }

public enum CheckOperator { Equal, NotEqual, Less, LessOrEqual, Greater, GreaterOrEqual, In, IsNull, IsNotNull }

public sealed record StructureConstraint(uint Id, string Name, string Definition, bool Validated)
{
    public ConstraintKind Kind { get; init; } = ConstraintKind.Other;
    public ConstraintTiming Timing { get; init; }
    public bool Enforced { get; init; } = true;

    /// <summary>The table a foreign key refers to, or 0.</summary>
    public uint ReferencedRelationId { get; init; }

    /// <summary>False for what the designer only shows, such as an exclusion constraint.</summary>
    public bool CanEdit => Kind is not (ConstraintKind.Other or ConstraintKind.NotNull);
}

/// <summary>An object that depends on the whole table, on one of its columns or on one of its constraints.</summary>
/// <param name="ColumnId">The column, or 0.</param>
/// <param name="ConstraintId">The constraint, or 0.</param>
/// <param name="ObjectId">The dependent object itself, to recognise a constraint of the same table.</param>
/// <param name="Automatic">True when it is removed as well; false when it prevents the removal.</param>
public sealed record StructureDependent(int ColumnId, uint ConstraintId, uint ObjectId, string Description, bool Automatic);

/// <summary>
/// Existing columns have stable IDs. New columns have no server ID yet. An existing column keeps its place in the
/// draft when it is removed, so that its removal is always intended.
/// </summary>
public sealed record DraftColumn(int? Id, string Name, string Type, bool Nullable = true,
    bool PrimaryKey = false, bool Unique = false, bool Identity = false, string? DefaultLiteral = null)
{
    public bool IdentityAlways { get; init; }

    /// <summary>The unchanged default of an existing column, or one of the provider's own expressions.</summary>
    public string? DefaultExpression { get; init; }
    public string? Comment { get; init; }

    /// <summary>Convert existing values with an explicit cast, which allows more conversions and checks less.</summary>
    public bool ExplicitCast { get; init; }
    public bool Removed { get; init; }
}

/// <summary>The definition of an existing constraint cannot change; remove it and add another.</summary>
public sealed record DraftConstraint(uint? Id, string Name, ConstraintKind Kind)
{
    public bool Removed { get; init; }

    /// <summary>For a new key: positions in <see cref="TableDraft.Columns"/>, in key order.</summary>
    public ValueList<int> Columns { get; init; } = [];
    public ForeignKeyTarget? Target { get; init; }
    public ReferentialAction OnUpdate { get; init; }
    public ReferentialAction OnDelete { get; init; }
    public bool MatchFull { get; init; }
    public ConstraintTiming Timing { get; init; }
    public CheckRule? Check { get; init; }

    /// <summary>False adds it without checking existing rows. Turning it on for an existing constraint checks them.</summary>
    public bool Validated { get; init; } = true;
}

/// <summary>A unique key of a table, by the identity of the table and its columns.</summary>
public sealed record ForeignKeyTarget(uint RelationId, string Schema, string Table, ValueList<TargetColumn> Columns);

public sealed record TargetColumn(int Id, string Name, string Type);

/// <summary>Conditions that must all hold, or of which one must.</summary>
public sealed record CheckRule(ValueList<CheckCondition> Conditions, bool MatchAny = false);

/// <param name="Column">Position in <see cref="TableDraft.Columns"/>.</param>
/// <param name="Values">Literals: none for a null test, several for In, otherwise one.</param>
public sealed record CheckCondition(int Column, CheckOperator Operator, ValueList<string> Values);

public sealed record TableDraft(string Name, ImmutableArray<DraftColumn> Columns)
{
    /// <summary>Null keeps the schema.</summary>
    public string? Schema { get; init; }

    /// <summary>Null keeps the owner.</summary>
    public string? Owner { get; init; }
    public string? Comment { get; init; }
    public ImmutableArray<DraftConstraint> Constraints { get; init; } = [];

    /// <summary>Drop the whole table. The rest of the draft is ignored.</summary>
    public bool Drop { get; init; }

    public bool Equals(TableDraft? other) =>
        other != null && Name == other.Name && Schema == other.Schema && Owner == other.Owner && Comment == other.Comment
        && Drop == other.Drop && Columns.SequenceEqual(other.Columns) && Constraints.SequenceEqual(other.Constraints);

    public override int GetHashCode() => HashCode.Combine(Name, Schema, Owner, Comment, Drop, Columns.Length, Constraints.Length);
}

/// <summary>In increasing strength.</summary>
public enum TableLock { ShareUpdateExclusive, ShareRowExclusive, AccessExclusive }

public sealed record ChangeStep(string Description, string Sql)
{
    /// <summary>What the step needs on the table being changed.</summary>
    public TableLock Lock { get; init; } = TableLock.AccessExclusive;

    /// <summary>True when the time it takes grows with the number of rows.</summary>
    public bool ReadsRows { get; init; }
}

public sealed record TableChangePlan(TableStructure Baseline, TableDraft Draft, ImmutableArray<ChangeStep> Steps)
{
    /// <summary>Good to know before applying.</summary>
    public ImmutableArray<string> Warnings { get; init; } = [];

    /// <summary>What the user has to accept explicitly, such as the loss of values.</summary>
    public ImmutableArray<string> Confirmations { get; init; } = [];

    /// <summary>What the user has to type before a table is dropped, or null.</summary>
    public string? RequiredName { get; init; }

    public string Sql => string.Join(Environment.NewLine, Steps.Select(s => s.Sql + ";"));
}

/// <summary>What the user accepted while reviewing a plan.</summary>
public sealed record PlanApproval(bool Acknowledged = false, string? TypedName = null)
{
    public bool Covers(TableChangePlan plan) =>
        (plan.Confirmations.IsEmpty || Acknowledged) && (plan.RequiredName is null || plan.RequiredName == TypedName);
}

public sealed class StructureConflictException() : InvalidOperationException(
    "The database structure or target changed. Reload the design before applying changes.");

/// <summary>Another session kept the table from being changed. Nothing was applied.</summary>
public sealed class StructureLockedException(string operation, Exception inner) : InvalidOperationException(
    $"{operation}: another session is using the table. No changes were applied. Review and try again when it has finished.", inner);
