using BeharDB.Providers.Abstractions;
using Npgsql;

namespace BeharDB.Providers.PostgreSql;

/// <summary>
/// Reads the catalog one tree level at a time. The tree uses its own pooled connections,
/// so browsing works while a query runs on the session connection. Keys and columns are read
/// on the session connection, so that a tab showing a table needs only that one.
/// </summary>
internal sealed class PostgreSqlMetadataReader : ICompletionMetadata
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

    private const string FunctionsSql = """
        select n.nspname, p.proname, p.pronargs > 0, p.proretset,
               pg_catalog.quote_ident(p.proname) <> p.proname,
               pg_catalog.pg_get_function_identity_arguments(p.oid),
               pg_catalog.pg_get_function_result(p.oid)
        from pg_catalog.pg_proc p
        join pg_catalog.pg_namespace n on n.oid = p.pronamespace
        where p.prokind in ('f', 'a', 'w')
          and p.prorettype not in ('pg_catalog.trigger'::regtype, 'pg_catalog.event_trigger'::regtype)
          and case when $1::text = '' then pg_catalog.pg_function_is_visible(p.oid)
                   else n.nspname = $1 end
          and pg_catalog.has_schema_privilege(n.oid, 'USAGE')
          and pg_catalog.has_function_privilege(p.oid, 'EXECUTE')
        order by n.nspname, p.proname, p.pronargs, p.oid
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

    // A key to a partitioned table has a copy for each of its partitions, on the same table. Those are left out.
    private const string ForeignKeysSql = """
        select fn.nspname, fc.relname,
               array_agg(a.attname::text order by k.ord),
               array_agg(fa.attname::text order by k.ord)
        from pg_catalog.pg_constraint con
        join pg_catalog.pg_class c on c.oid = con.conrelid
        join pg_catalog.pg_namespace n on n.oid = c.relnamespace
        join pg_catalog.pg_class fc on fc.oid = con.confrelid
        join pg_catalog.pg_namespace fn on fn.oid = fc.relnamespace
        cross join lateral unnest(con.conkey, con.confkey) with ordinality k(attnum, fattnum, ord)
        join pg_catalog.pg_attribute a on a.attrelid = con.conrelid and a.attnum = k.attnum
        join pg_catalog.pg_attribute fa on fa.attrelid = con.confrelid and fa.attnum = k.fattnum
        where con.contype = 'f' and n.nspname = $1 and c.relname = $2
          and not exists (select from pg_catalog.pg_constraint parent
                          where parent.oid = con.conparentid and parent.conrelid = con.conrelid)
        group by con.oid, con.conname, fn.nspname, fc.relname
        order by con.conname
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

    public async Task<IReadOnlyList<CompletionFunction>> GetCompletionFunctionsAsync(string? schema, CancellationToken ct)
    {
        await using var command = _dataSource.CreateCommand(FunctionsSql);
        command.Parameters.Add(new NpgsqlParameter { Value = schema ?? "" });
        await using var reader = await command.ExecuteReaderAsync(ct);
        var functions = new List<CompletionFunction>();
        while (await reader.ReadAsync(ct))
        {
            string name = reader.GetString(1);
            string signature = $"{name}({reader.GetString(5)}) → {reader.GetString(6)}";
            functions.Add(new(name, reader.GetString(0), signature, reader.GetBoolean(2),
                reader.GetBoolean(3), reader.GetBoolean(4)));
        }
        return functions;
    }

    public async Task<IReadOnlyList<string>> GetSearchPathAsync(CancellationToken ct)
    {
        await using var command = _dataSource.CreateCommand("select unnest(pg_catalog.current_schemas(true))");
        await using var reader = await command.ExecuteReaderAsync(ct);
        var path = new List<string>();
        while (await reader.ReadAsync(ct))
        {
            path.Add(reader.GetString(0));
        }
        return path;
    }

    public async Task<IReadOnlyList<string>> GetCompletionColumnsAsync(DbObjectNode relation, CancellationToken ct)
    {
        // The editor may be executing on _connection, or inside an explicit transaction.
        await using var command = _dataSource.CreateCommand(ColumnsSql);
        command.Parameters.Add(new NpgsqlParameter { Value = relation.Schema });
        command.Parameters.Add(new NpgsqlParameter { Value = relation.Name });
        await using var reader = await command.ExecuteReaderAsync(ct);
        var columns = new List<string>();
        while (await reader.ReadAsync(ct))
        {
            columns.Add(reader.GetString(0));
        }
        return columns;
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

    public async Task<IReadOnlyList<ForeignKey>> GetForeignKeysAsync(DbObjectNode table, CancellationToken ct = default)
    {
        var keys = new List<ForeignKey>();
        await using var command = new NpgsqlCommand(ForeignKeysSql, _connection);
        command.Parameters.Add(new NpgsqlParameter { Value = table.Schema ?? "public" });
        command.Parameters.Add(new NpgsqlParameter { Value = table.Name });
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            keys.Add(new ForeignKey(
                reader.GetFieldValue<string[]>(2),
                new DbObjectNode(DbObjectKind.Table, reader.GetString(1), Schema: reader.GetString(0)),
                reader.GetFieldValue<string[]>(3)));
        }
        return keys;
    }
}
