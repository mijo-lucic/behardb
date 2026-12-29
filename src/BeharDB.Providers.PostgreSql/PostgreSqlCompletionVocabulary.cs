using BeharDB.Providers.Abstractions;

namespace BeharDB.Providers.PostgreSql;

public sealed partial class PostgreSqlDialect
{
    public string SystemFunctionSchema => "pg_catalog";

    // These lists also work in a new query tab before its first connection.
    private static readonly string[] Statements =
    [
        "SELECT", "WITH", "INSERT INTO", "UPDATE", "DELETE FROM", "VALUES", "EXPLAIN", "CREATE", "ALTER", "DROP",
        "TRUNCATE", "BEGIN", "COMMIT", "ROLLBACK", "SAVEPOINT", "RELEASE", "SET", "SHOW", "RESET", "CALL", "DO",
        "GRANT", "REVOKE", "COPY", "VACUUM", "ANALYZE", "REFRESH MATERIALIZED VIEW", "MERGE INTO"
    ];

    private static readonly string[] Expressions =
    [
        "CASE", "NULL", "TRUE", "FALSE", "NOT", "EXISTS", "ARRAY", "INTERVAL", "CURRENT_DATE", "CURRENT_TIME",
        "CURRENT_TIMESTAMP", "CURRENT_USER", "CURRENT_SCHEMA", "SESSION_USER", "LOCALTIME", "LOCALTIMESTAMP"
    ];

    private static readonly string[] AfterRelation =
    [
        "WHERE", "JOIN", "LEFT JOIN", "RIGHT JOIN", "INNER JOIN", "FULL JOIN", "CROSS JOIN", "NATURAL JOIN",
        "GROUP BY", "ORDER BY", "LIMIT", "OFFSET", "AS", "UNION", "UNION ALL", "INTERSECT", "EXCEPT",
        "FETCH FIRST", "FOR UPDATE", "RETURNING"
    ];

    private static readonly string[] Operators =
    [
        "AND", "OR", "IS NULL", "IS NOT NULL", "IS DISTINCT FROM", "IN", "NOT IN", "LIKE", "ILIKE",
        "BETWEEN", "NOT", "SIMILAR TO", "ANY", "ALL", "AT TIME ZONE"
    ];

    private static readonly string[] ObjectTypes =
    [
        "TABLE", "VIEW", "MATERIALIZED VIEW", "INDEX", "SCHEMA", "DATABASE", "FUNCTION", "PROCEDURE", "SEQUENCE",
        "TYPE", "ROLE", "EXTENSION", "TRIGGER", "USER"
    ];

    private static IReadOnlyList<string> KeywordsFor(string clause, string previous, string beforePrevious,
        CompletionTarget target)
    {
        if (target == CompletionTarget.Relation)
            return clause is "from" or "join" ? ["LATERAL", "ONLY"] : [];

        // A fixed phrase is more useful than a list of unrelated words after its first token.
        switch (previous)
        {
            case "order": case "group": case "partition": return ["BY"];
            case "left": case "right": case "full": return ["JOIN", "OUTER JOIN"];
            case "cross": case "inner": case "outer": case "natural": return ["JOIN"];
            case "insert": case "merge": return ["INTO"];
            case "delete": return ["FROM"];
            case "with": return ["RECURSIVE"];
            case "union": case "intersect": case "except": return ["SELECT", "ALL", "DISTINCT"];
            case "is": return ["NULL", "NOT NULL", "TRUE", "FALSE", "DISTINCT FROM", "NOT DISTINCT FROM"];
            case "not": return ["NULL", "IN", "EXISTS", "LIKE", "ILIKE", "BETWEEN", "DISTINCT FROM"];
            case "nulls": return ["FIRST", "LAST"];
            case "case": return ["WHEN"];
            case "create": return [.. ObjectTypes, "OR REPLACE", "TEMPORARY TABLE", "UNIQUE INDEX"];
            case "alter": case "drop": case "replace": return ObjectTypes;
            case "table": case "index": case "schema": case "view": case "extension":
                return beforePrevious == "create" ? ["IF NOT EXISTS"] : ["IF EXISTS"];
            case "conflict": return ["DO NOTHING", "DO UPDATE SET"];
            case "over": return ["PARTITION BY", "ORDER BY"];
            case "explain": return ["ANALYZE", "SELECT", "INSERT INTO", "UPDATE", "DELETE FROM", "WITH"];
            case "(" when beforePrevious == "over": return ["PARTITION BY", "ORDER BY"];
            case "(": return beforePrevious is "exists" or "in" or "as" or "from" or "join"
                ? ["SELECT", "WITH", "VALUES"] : ["SELECT", "DISTINCT", .. Expressions];
            case "select": return ["DISTINCT", "ALL", .. Expressions];
            case "by": case "distinct": case "returning": return Expressions;
            case "where": case "on": case "having": case "and": case "or": case "then": case "else":
            case "=": case ">": case "<": case "+": case "-": case ",":
                return Expressions;
            case "as": return [];
        }

        return clause switch
        {
            "from" => AfterRelation,
            "join" => ["ON", "USING", .. AfterRelation],
            "select" => ["FROM", "AS", "WHERE", "OVER", "FILTER", "WHEN", "THEN", "ELSE", "END", "ORDER BY",
                "LIMIT", "UNION", "UNION ALL", .. Expressions],
            "on" => [.. Operators, .. AfterRelation],
            "where" or "having" => [.. Operators, "GROUP BY", "HAVING", "ORDER BY", "LIMIT", "OFFSET", "RETURNING"],
            "by" => ["ASC", "DESC", "NULLS FIRST", "NULLS LAST", "HAVING", "ORDER BY", "LIMIT", "OFFSET"],
            "into" => ["VALUES", "SELECT", "DEFAULT VALUES", "ON CONFLICT", "RETURNING"],
            "update" => ["SET"],
            "set" => ["FROM", "WHERE", "RETURNING", .. Expressions],
            "values" => ["ON CONFLICT", "RETURNING", "DEFAULT", .. Expressions],
            "returning" => ["AS", .. Expressions],
            "limit" => ["ALL", "OFFSET"],
            "offset" => ["LIMIT", "FETCH FIRST"],
            _ => Statements
        };
    }

    // SQL syntax such as COALESCE does not have a corresponding row in pg_proc.
    private static readonly CompletionFunction[] SqlForms = Functions(
        "coalesce nullif greatest least cast extract position overlay substring trim", sqlForm: true);

    private static readonly CompletionFunction[] CommonFunctions =
    [
        .. Functions("count sum avg min max lower upper length date_trunc"),
        .. Functions("now row_number rank dense_rank", arguments: false),
        .. Functions("array_agg string_agg json_agg jsonb_agg bool_and bool_or " +
            "json_object_agg jsonb_object_agg stddev variance abs ceil floor round trunc mod power sqrt " +
            "sign log ln exp random_normal char_length octet_length concat concat_ws " +
            "left right substr replace split_part repeat reverse lpad rpad btrim ltrim rtrim initcap " +
            "regexp_replace regexp_match regexp_split_to_array format encode decode md5 to_char to_date " +
            "to_number to_timestamp date_part date_bin age timezone make_date make_interval " +
            "array_length array_position array_to_string array_append string_to_array cardinality " +
            "json_build_object jsonb_build_object json_build_array jsonb_build_array jsonb_array_length " +
            "jsonb_set jsonb_typeof to_json to_jsonb lag lead first_value last_value nth_value ntile " +
            "pg_typeof pg_size_pretty pg_relation_size pg_total_relation_size current_setting"),
        .. Functions("clock_timestamp statement_timestamp transaction_timestamp random pi gen_random_uuid " +
            "percent_rank cume_dist current_database version pg_backend_pid", arguments: false),
        .. Functions("generate_series generate_subscripts unnest json_each jsonb_each jsonb_each_text " +
            "json_array_elements jsonb_array_elements jsonb_array_elements_text regexp_split_to_table", returnsSet: true)
    ];

    private static readonly CompletionFunction[] UnqualifiedFunctions = [.. SqlForms, .. CommonFunctions];

    private static CompletionFunction[] Functions(string names, bool arguments = true, bool returnsSet = false, bool sqlForm = false) =>
        names.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(name => new CompletionFunction(name, sqlForm ? null : "pg_catalog", HasArguments: arguments,
                ReturnsSet: returnsSet)).ToArray();

    private static IReadOnlyList<CompletionFunction> BuiltInsFor(string? schema) => schema switch
    {
        null => UnqualifiedFunctions,
        "pg_catalog" => CommonFunctions,
        _ => []
    };
}
