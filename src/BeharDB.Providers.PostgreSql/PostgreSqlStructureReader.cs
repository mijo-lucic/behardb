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
               end,
               obj_description(c.oid, 'pg_class'), nullif(greatest(c.reltuples, 0), 0)::bigint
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

    // Through jsonb, since servers before PostgreSQL 18 have no conenforced.
    private const string ConstraintsSql = """
        select k.oid, k.conname, pg_get_constraintdef(k.oid), k.convalidated, k.contype::text,
               k.condeferrable, k.condeferred, k.confrelid,
               coalesce((to_jsonb(k) ->> 'conenforced')::bool, true)
        from pg_constraint k where k.conrelid = $1 order by k.oid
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

    // An object can depend on a column twice, automatically and not; the automatic one decides, as it does in a drop.
    // The defaults of the table's own columns are reported as the table itself.
    private const string DependentsSql = """
        select case when d.refclassid = 'pg_class'::regclass and d.refobjid = $1 then d.refobjsubid else 0 end as col,
               coalesce(k.oid, 0::oid) as con,
               case when d.classid = 'pg_attrdef'::regclass and ad.adrelid = $1 then $1 else d.objid end as obj,
               pg_describe_object(d.classid, d.objid, d.objsubid) as description,
               bool_or(d.deptype in ('a', 'i')) as automatic
        from pg_depend d
        left join pg_constraint k on k.conrelid = $1
             and ((d.refclassid = 'pg_constraint'::regclass and d.refobjid = k.oid)
                  or (d.refclassid = 'pg_class'::regclass and d.refobjid = k.conindid and k.contype in ('p', 'u', 'x')))
        left join pg_attrdef ad on d.classid = 'pg_attrdef'::regclass and ad.oid = d.objid
        where ((d.refclassid = 'pg_class'::regclass and d.refobjid = $1) or k.oid is not null)
          and d.classid <> 'pg_type'::regclass
          and not (ad.oid is not null and ad.adrelid = $1 and ad.adnum = d.refobjsubid)
          and not (d.classid = 'pg_class'::regclass and exists (select from pg_class c where c.oid = d.objid and c.relkind = 't'))
          and not (d.classid = 'pg_trigger'::regclass and exists (select from pg_trigger t where t.oid = d.objid and t.tgisinternal))
          and not (d.classid = 'pg_constraint'::regclass and exists (select from pg_constraint n where n.oid = d.objid and n.contype = 'n'))
        group by 1, 2, 3, 4
        order by 1, 2, 4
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
                Text(reader, 6), Text(reader, 7), [], [], [])
            {
                Comment = Text(reader, 8),
                EstimatedRows = reader.IsDBNull(9) ? null : reader.GetInt64(9),
            };
        }

        if (table == null) return structure;
        return structure with
        {
            Columns = await ReadListAsync(ColumnsSql, r => new StructureColumn(r.GetInt32(0), r.GetString(1),
                r.GetString(2), r.GetBoolean(3), r.GetInt32(4), Text(r, 5), Text(r, 6), Text(r, 7))),
            Constraints = await ReadListAsync(ConstraintsSql, r => new StructureConstraint(
                r.GetFieldValue<uint>(0), r.GetString(1), r.GetString(2), r.GetBoolean(3))
            {
                Kind = r.GetString(4) switch
                {
                    "p" => ConstraintKind.PrimaryKey,
                    "u" => ConstraintKind.Unique,
                    "f" => ConstraintKind.ForeignKey,
                    "c" => ConstraintKind.Check,
                    "n" => ConstraintKind.NotNull,
                    _ => ConstraintKind.Other,
                },
                Timing = !r.GetBoolean(5) ? ConstraintTiming.NotDeferrable
                    : r.GetBoolean(6) ? ConstraintTiming.InitiallyDeferred : ConstraintTiming.InitiallyImmediate,
                ReferencedRelationId = r.GetFieldValue<uint>(7),
                Enforced = r.GetBoolean(8),
            }),
            Dependencies = await ReadListAsync(DependenciesSql, r => r.GetString(0)),
            Dependents = await ReadListAsync(DependentsSql, r => new StructureDependent(r.GetInt32(0),
                r.GetFieldValue<uint>(1), r.GetFieldValue<uint>(2), r.GetString(3), r.GetBoolean(4))),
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

    private const string SchemasSql = """
        select nspname from pg_namespace
        where left(nspname, 3) <> 'pg_' and nspname <> 'information_schema' and has_schema_privilege(oid, 'CREATE')
        order by nspname
        """;

    private const string OwnersSql = """
        select rolname from pg_roles where left(rolname, 3) <> 'pg_' and pg_has_role(oid, 'MEMBER') order by rolname
        """;

    // What a foreign key can refer to: whole-table unique keys on plain columns that are checked at once.
    private const string KeysSql = """
        select i.indexrelid, c.oid, n.nspname, c.relname, a.attnum::int, a.attname, format_type(a.atttypid, a.atttypmod)
        from pg_index i
        join pg_class c on c.oid = i.indrelid
        join pg_namespace n on n.oid = c.relnamespace
        cross join lateral unnest(i.indkey::int2[]) with ordinality as k(attnum, position)
        join pg_attribute a on a.attrelid = c.oid and a.attnum = k.attnum
        where i.indisunique and i.indisvalid and i.indimmediate and i.indpred is null and i.indexprs is null
          and k.position <= i.indnkeyatts and c.relkind in ('r', 'p') and c.relpersistence = 'p'
          and left(n.nspname, 3) <> 'pg_' and n.nspname <> 'information_schema' and has_schema_privilege(n.oid, 'USAGE')
        order by n.nspname, c.relname, i.indisprimary desc, i.indexrelid, k.position
        """;

    internal static async Task<DesignChoices> ReadChoicesAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        var schemas = await ReadAsync(SchemasSql, r => r.GetString(0));
        var owners = await ReadAsync(OwnersSql, r => r.GetString(0));
        var columns = await ReadAsync(KeysSql, r => (Index: r.GetFieldValue<uint>(0), Table: r.GetFieldValue<uint>(1),
            Schema: r.GetString(2), Name: r.GetString(3), Column: new TargetColumn(r.GetInt32(4), r.GetString(5), r.GetString(6))));
        return new DesignChoices([.. schemas], [.. owners], [.. columns.GroupBy(c => c.Index).Select(key =>
            new ForeignKeyTarget(key.First().Table, key.First().Schema, key.First().Name, [.. key.Select(c => c.Column)]))]);

        async Task<List<T>> ReadAsync<T>(string sql, Func<NpgsqlDataReader, T> convert)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await using var rows = await command.ExecuteReaderAsync(ct);
            var result = new List<T>();
            while (await rows.ReadAsync(ct)) result.Add(convert(rows));
            return result;
        }
    }

    private static string? Text(NpgsqlDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : reader.GetString(index);
}
