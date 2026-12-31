using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;

namespace BeharDB.Providers.PostgreSql;

/// <summary>
/// A built-in type the designer can write. It is always put together again from known parts, so that text typed
/// for a type never reaches a statement as it is.
/// </summary>
/// <param name="Name">The name in <see cref="Names"/>.</param>
/// <param name="Sql">Such as varchar(20).</param>
/// <param name="Canonical">The same type as format_type writes it, such as character varying(20).</param>
internal sealed partial record PostgreSqlType(string Name, int? Length, int? Scale, string Sql, string Canonical)
{
    internal static readonly ImmutableArray<string> Names =
    [
        "bigint", "integer", "smallint", "numeric", "real", "double precision", "boolean", "text", "varchar", "char",
        "uuid", "date", "time", "timetz", "timestamp", "timestamptz", "interval", "jsonb", "json", "bytea", "inet",
    ];

    private static readonly Dictionary<string, string> Aliases = new()
    {
        ["int"] = "integer", ["int2"] = "smallint", ["int4"] = "integer", ["int8"] = "bigint", ["decimal"] = "numeric",
        ["float4"] = "real", ["float8"] = "double precision", ["bool"] = "boolean", ["character varying"] = "varchar",
        ["character"] = "char", ["time without time zone"] = "time", ["time with time zone"] = "timetz",
        ["timestamp without time zone"] = "timestamp", ["timestamp with time zone"] = "timestamptz",
    };

    /// <summary>Null for a type the designer does not know, or a length it cannot have.</summary>
    internal static PostgreSqlType? Parse(string text)
    {
        var match = Pattern().Match(text);
        if (!match.Success) return null;
        string name = Spaces().Replace((match.Groups["name"].Value + match.Groups["zone"].Value).ToLowerInvariant(), " ");
        name = Aliases.GetValueOrDefault(name, name);
        if (!Names.Contains(name)) return null;

        int? length = Number(match.Groups["length"]), scale = Number(match.Groups["scale"]);
        bool valid = name switch
        {
            "varchar" or "char" => length is null or (>= 1 and <= 10485760) && scale is null,
            "numeric" => length is null or (>= 1 and <= 1000) && scale is null or (>= -1000 and <= 1000),
            "time" or "timetz" or "timestamp" or "timestamptz" or "interval" => length is null or <= 6 && scale is null,
            _ => length is null && scale is null,
        };
        if (!valid) return null;

        string size = length is null ? "" : scale is null ? $"({length})" : $"({length},{scale})";
        string canonical = name switch
        {
            "varchar" => "character varying" + size,
            "char" => $"character({length ?? 1})",
            "numeric" when length != null => $"numeric({length},{scale ?? 0})",
            "time" or "timestamp" => $"{name}{size} without time zone",
            "timetz" => $"time{size} with time zone",
            "timestamptz" => $"timestamp{size} with time zone",
            _ => name + size,
        };
        return new PostgreSqlType(name, length, scale, name + size, canonical);
    }

    internal static bool Same(string left, string right) =>
        left == right || (Parse(left) is { } a && Parse(right) is { } b && a.Canonical == b.Canonical);

    internal bool IsInteger => Name is "smallint" or "integer" or "bigint";

    /// <summary>True when every value of the other type stays as it is in this one.</summary>
    internal bool Holds(PostgreSqlType other) => (other.Name, Name) switch
    {
        ("smallint", "smallint" or "integer" or "bigint") or ("integer", "integer" or "bigint") or ("bigint", "bigint") => true,
        ("smallint" or "integer" or "bigint", "numeric") => Length is null,
        ("numeric", "numeric") => Length is null || (other.Length is { } digits && (Scale ?? 0) >= (other.Scale ?? 0)
            && Length - (Scale ?? 0) >= digits - (other.Scale ?? 0)),
        ("real", "double precision") or ("varchar", "text") or ("date", "timestamp") => true,
        ("varchar", "varchar") => Length is null || other.Length <= Length,
        _ => Canonical == other.Canonical,
    };

    private static int? Number(Group group) =>
        group.Success ? int.Parse(group.Value, CultureInfo.InvariantCulture) : null;

    [GeneratedRegex(@"^\s*(?<name>[a-z][a-z0-9 ]*?)\s*(?:\(\s*(?<length>[0-9]{1,8})\s*(?:,\s*(?<scale>-?[0-9]{1,4})\s*)?\))?(?<zone>\s+with(?:out)?\s+time\s+zone)?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    [GeneratedRegex(" +")]
    private static partial Regex Spaces();
}
