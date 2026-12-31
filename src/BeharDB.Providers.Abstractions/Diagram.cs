namespace BeharDB.Providers.Abstractions;

/// <summary>
/// Optional for a session's <see cref="IDbSession.Metadata"/>: reads a whole schema at once for an ER diagram,
/// with a few queries instead of a few for each table. A provider that has it says so with
/// <see cref="ProviderCapabilities.Diagrams"/>.
/// </summary>
public interface IDiagramMetadata
{
    Task<SchemaDiagram> GetSchemaDiagramAsync(string schema, CancellationToken ct = default);
}

/// <summary>The tables of one schema and the foreign keys of those tables, which may refer to tables in other schemas.</summary>
public sealed record SchemaDiagram(string Schema, IReadOnlyList<DiagramTable> Tables, IReadOnlyList<DiagramReference> References);

public sealed record DiagramTable(string Name, IReadOnlyList<DiagramColumn> Columns);

/// <param name="Type">As the database writes it, such as varchar(20).</param>
public sealed record DiagramColumn(string Name, string Type, bool IsNullable, bool IsPrimaryKey);

/// <summary>A foreign key of a table of the schema.</summary>
/// <param name="Table">The table of the schema that has the key.</param>
/// <param name="Columns">Its columns that hold the reference.</param>
/// <param name="TargetColumns">The columns referred to, in the order of <paramref name="Columns"/>.</param>
public sealed record DiagramReference(
    string Name, string Table, IReadOnlyList<string> Columns, string TargetSchema, string TargetTable, IReadOnlyList<string> TargetColumns);
