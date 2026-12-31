using System.Collections.Immutable;
using BeharDB.Providers.Abstractions;
using Npgsql;

namespace BeharDB.Providers.PostgreSql;

/// <summary>Runs within a consistent read snapshot or after Apply has locked the relation.</summary>
internal static class PostgreSqlStructureReader
{
    private const string TargetSql = """
        select d.datname, d.oid, current_user, n.oid, current_setting('max_identifier_length')::int,
               c.oid, pg_get_userbyid(c.relowner),
               case
                 when current_setting('server_encoding') <> 'UTF8' then 'Editing requires a UTF-8 database.'
                 when left(n.nspname, 3) = 'pg_' or n.nspname = 'information_schema'
                    then 'System schemas are read-only.'
                 when c.relkind <> 'r' or c.relpersistence <> 'p' or c.reloftype <> 0
                   or exists (select from pg_inherits where inhrelid = c.oid or inhparent = c.oid)
                    then 'Only ordinary permanent tables without inheritance can be edited.'
                 when exists (select from pg_depend where classid = 'pg_class'::regclass
                              and objid = c.oid and deptype = 'e')
                    then 'Extension tables are read-only.'
               end
        from pg_database d cross join pg_namespace n
        left join pg_class c on c.relnamespace = n.oid and c.relname::text = $2
        where d.datname = current_database() and n.nspname::text = $1
        """;

    private const string ColumnsSql = """
        select a.attnum::int, a.attname, format_type(a.atttypid, a.atttypmod), not a.attnotnull,
               coalesce(array_position(k.conkey, a.attnum), 0), pg_get_expr(ad.adbin, ad.adrelid),
               case when a.attidentity = 'a' then 'Identity always'
                    when a.attidentity = 'd' then 'Identity by default'
                    when a.attgenerated = 's' then 'Generated stored'
                    when a.attgenerated = 'v' then 'Generated virtual' end,
               col_description(a.attrelid, a.attnum)
        from pg_attribute a
        left join pg_attrdef ad on ad.adrelid = a.attrelid and ad.adnum = a.attnum
        left join pg_constraint k on k.conrelid = a.attrelid and k.contype = 'p'
        where a.attrelid = $1 and a.attnum > 0 and not a.attisdropped
        order by a.attnum
        """;

    private const string ConstraintsSql = """
        select oid, conname, pg_get_constraintdef(oid), convalidated
        from pg_constraint where conrelid = $1 order by oid
        """;

    private const string DependenciesSql = """
        select distinct pg_describe_object(classid, objid, objsubid)
        from pg_depend
        where refclassid = 'pg_class'::regclass and refobjid = $1
          and (classid in ('pg_rewrite'::regclass, 'pg_class'::regclass, 'pg_trigger'::regclass, 'pg_policy'::regclass)
               or (classid = 'pg_constraint'::regclass and exists
                   (select from pg_constraint fk where fk.oid = objid and fk.confrelid = $1 and fk.contype = 'f')))
        order by 1
        """;

    internal static async Task<TableStructure> ReadAsync(NpgsqlConnection connection, string schema,
        string? table, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(TargetSql, connection);
        command.Parameters.AddWithValue(schema);
        command.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Text, (object?)table ?? DBNull.Value);
        TableStructure structure;
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct) || (table != null && reader.IsDBNull(5)))
                throw new StructureConflictException();

            var target = new DesignTarget(reader.GetString(0), reader.GetFieldValue<uint>(1), reader.GetString(2),
                schema, reader.GetFieldValue<uint>(3), reader.GetInt32(4));
            structure = new TableStructure(target, table, table == null ? 0 : reader.GetFieldValue<uint>(5),
                Text(reader, 6), Text(reader, 7), [], [], []);
        }

        if (table == null) return structure;
        return structure with
        {
            Columns = await ReadListAsync(ColumnsSql, r => new StructureColumn(r.GetInt32(0), r.GetString(1),
                r.GetString(2), r.GetBoolean(3), r.GetInt32(4), Text(r, 5), Text(r, 6), Text(r, 7))),
            Constraints = await ReadListAsync(ConstraintsSql, r => new StructureConstraint(
                r.GetFieldValue<uint>(0), r.GetString(1), r.GetString(2), r.GetBoolean(3))),
            Dependencies = await ReadListAsync(DependenciesSql, r => r.GetString(0)),
        };

        async Task<ImmutableArray<T>> ReadListAsync<T>(string sql, Func<NpgsqlDataReader, T> convert)
        {
            await using var query = new NpgsqlCommand(sql, connection);
            query.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Oid, structure.RelationId);
            await using var rows = await query.ExecuteReaderAsync(ct);
            var result = ImmutableArray.CreateBuilder<T>();
            while (await rows.ReadAsync(ct)) result.Add(convert(rows));
            return result.ToImmutable();
        }
    }

    private static string? Text(NpgsqlDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : reader.GetString(index);
}
