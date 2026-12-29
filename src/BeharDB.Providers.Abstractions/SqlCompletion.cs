namespace BeharDB.Providers.Abstractions;

/// <summary>Optional catalog reads that, including GetChildrenAsync, are safe while a query runs.</summary>
public interface ICompletionMetadata : IMetadataReader
{
    Task<IReadOnlyList<string>> GetSearchPathAsync(CancellationToken ct);
    Task<IReadOnlyList<string>> GetCompletionColumnsAsync(DbObjectNode relation, CancellationToken ct);
    /// <summary>Use the effective search path when schema is null. Return one row per overload.</summary>
    Task<IReadOnlyList<CompletionFunction>> GetCompletionFunctionsAsync(string? schema, CancellationToken ct);
}

public sealed record CompletionFunction(string Name, string? Schema = null, string? Signature = null,
    bool HasArguments = true, bool ReturnsSet = false, bool RequiresQuotes = false);

/// <summary>Optional support for analyzing incomplete SQL without executing it.</summary>
public interface ICompletionDialect : ISqlDialect
{
    string SystemFunctionSchema { get; }
    CompletionContext? GetCompletionContext(string script, int caret, CancellationToken ct);
}

public enum CompletionTarget { Relation, Column, Keyword }

/// <summary>A named output, an unnamed expression, or a wildcard expanded from a source on demand.</summary>
public sealed record ProjectedColumn(string? Name, RelationReference? Wildcard = null);

public sealed record RelationReference(string? Schema, string Name, string? Alias)
{
    public string VisibleName => Alias ?? Name;

    /// <summary>Null identifies a catalog relation. An empty projection is a query with unknown outputs.</summary>
    public IReadOnlyList<ProjectedColumn>? Projection { get; init; }
    public IReadOnlyList<string> ColumnAliases { get; init; } = [];
    public int OuterLevels { get; init; }
}

/// <summary>Offsets cover the whole identifier, even when the caret is in the middle of it.</summary>
public sealed record CompletionContext(
    int Start, int Length, string Prefix, bool Quoted, string? Qualifier,
    CompletionTarget Target, IReadOnlyList<RelationReference> Sources)
{
    public IReadOnlyList<string> CommonTableExpressions { get; init; } = [];
    public IReadOnlyList<string> Keywords { get; init; } = [];
    public IReadOnlyList<CompletionFunction> BuiltIns { get; init; } = [];
    public bool AllowFunctions { get; init; }
    public bool HasArgumentList { get; init; }
}
