using BeharDB.Providers.Abstractions;
using Npgsql;

namespace BeharDB.Providers.PostgreSql;

/// <summary>
/// Reads the catalog one tree level at a time. The tree uses its own pooled connections,
/// so browsing works while a query runs on the session connection. Keys and columns are read
/// on the session connection, so that a tab showing a table needs only that one.
/// </summary>
internal sealed class PostgreSqlMetadataReader : IMetadataReader
{
    private const string SchemasSql = """
        select nspname
        from pg_catalog.pg_namespace
        where nspname not like 'pg\_toast%' and nspname not like 'pg\_temp%'
        order by nspname
        """;

    private const string RelationsSql = """
        select c.relname, c.relkind
        from pg_catalog.pg_class c
        join pg_catalog.pg_namespace n on n.oid = c.relnamespace
        where n.nspname = $1 and c.relkind in ('r', 'p', 'v', 'm')
        order by c.relname
        """;

    private const string PrimaryKeySql = """
        select a.attname
        from pg_catalog.pg_index i
        join pg_catalog.pg_class c on c.oid = i.indrelid
        join pg_catalog.pg_namespace n on n.oid = c.relnamespace
        cross join lateral unnest(i.indkey::int2[]) with ordinality k(attnum, ord)
        join pg_catalog.pg_attribute a on a.attrelid = c.oid and a.attnum = k.attnum
        where i.indisprimary and k.ord <= i.indnkeyatts and n.nspname = $1 and c.relname = $2
        order by k.ord
        """;

    private const string ColumnsSql = """
        select a.attname,
               not a.attnotnull,
               a.atthasdef or a.attidentity <> '',
               a.attgenerated <> '' or a.attidentity = 'a'
        from pg_catalog.pg_attribute a
        join pg_catalog.pg_class c on c.oid = a.attrelid
        join pg_catalog.pg_namespace n on n.oid = c.relnamespace
        where a.attnum > 0 and not a.attisdropped and n.nspname = $1 and c.relname = $2
        order by a.attnum
        """;

    private readonly NpgsqlDataSource _dataSource;
    private readonly NpgsqlConnection _connection;

    public PostgreSqlMetadataReader(NpgsqlDataSource dataSource, NpgsqlConnection connection)
    {
        _dataSource = dataSource;
        _connection = connection;
    }

    public async Task<IReadOnlyList<DbObjectNode>> GetChildrenAsync(DbObjectNode? parent, CancellationToken ct = default)
    {
        var nodes = new List<DbObjectNode>();

        if (parent is null)
        {
            await using var command = _dataSource.CreateCommand(SchemasSql);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                nodes.Add(new DbObjectNode(DbObjectKind.Schema, reader.GetString(0), HasChildren: true));
            }
        }
        else if (parent.Kind == DbObjectKind.Schema)
        {
            await using var command = _dataSource.CreateCommand(RelationsSql);
            command.Parameters.Add(new NpgsqlParameter { Value = parent.Name });
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var kind = reader.GetChar(1) switch
                {
                    'v' => DbObjectKind.View,
                    'm' => DbObjectKind.MaterializedView,
                    _ => DbObjectKind.Table,
                };
                nodes.Add(new DbObjectNode(kind, reader.GetString(0), Schema: parent.Name));
            }
        }

        return nodes;
    }

    public async Task<IReadOnlyList<string>> GetPrimaryKeyAsync(DbObjectNode table, CancellationToken ct = default)
    {
        var columns = new List<string>();
        await using var command = new NpgsqlCommand(PrimaryKeySql, _connection);
        command.Parameters.Add(new NpgsqlParameter { Value = table.Schema ?? "public" });
        command.Parameters.Add(new NpgsqlParameter { Value = table.Name });
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            columns.Add(reader.GetString(0));
        }
        return columns;
    }

    public async Task<IReadOnlyList<TableColumn>> GetColumnsAsync(DbObjectNode table, CancellationToken ct = default)
    {
        var columns = new List<TableColumn>();
        await using var command = new NpgsqlCommand(ColumnsSql, _connection);
        command.Parameters.Add(new NpgsqlParameter { Value = table.Schema ?? "public" });
        command.Parameters.Add(new NpgsqlParameter { Value = table.Name });
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            columns.Add(new TableColumn(
                reader.GetString(0), IsNullable: reader.GetBoolean(1), HasDefault: reader.GetBoolean(2), IsReadOnly: reader.GetBoolean(3)));
        }
        return columns;
    }
}
