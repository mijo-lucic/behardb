using System.Globalization;
using BeharDB.Providers.Abstractions;

namespace BeharDB.Providers.PostgreSql;

public sealed partial class PostgreSqlDialect : ICompletionDialect
{
    internal static readonly PostgreSqlDialect Instance = new();

    public string QuoteIdentifier(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    /// <summary>
    /// Splits on semicolons outside string literals, quoted identifiers, comments
    /// (block comments nest in PostgreSQL) and dollar-quoted bodies.
    /// Backslash escapes in E'' strings are not handled yet.
    /// </summary>
    public IReadOnlyList<SqlStatement> SplitStatements(string script)
    {
        var result = new List<SqlStatement>();
        int start = 0, i = 0, n = script.Length;

        while (i < n)
        {
            char c = script[i];
            if (c == '\'' || c == '"')
            {
                i = SkipQuoted(script, i, c);
            }
            else if (c == '-' && i + 1 < n && script[i + 1] == '-')
            {
                int end = script.IndexOf('\n', i);
                i = end < 0 ? n : end + 1;
            }
            else if (c == '/' && i + 1 < n && script[i + 1] == '*')
            {
                i = SkipBlockComment(script, i);
            }
            else if (c == '$' && TryReadDollarTag(script, i, out string tag))
            {
                int end = script.IndexOf(tag, i + tag.Length, StringComparison.Ordinal);
                i = end < 0 ? n : end + tag.Length;
            }
            else if (c == ';')
            {
                Add(script, start, i, result);
                start = ++i;
            }
            else
            {
                i++;
            }
        }

        Add(script, start, n, result);
        return result;
    }

    /// <summary>
    /// True for SET and RESET, which change the session and no data. Only for a statement that the server
    /// takes as a single one: what follows the first word is not looked at.
    /// </summary>
    internal static bool IsSetting(string statement)
    {
        int i = 0;
        while (i < statement.Length)
        {
            if (char.IsWhiteSpace(statement[i]))
            {
                i++;
            }
            else if (string.CompareOrdinal(statement, i, "--", 0, 2) == 0)
            {
                int end = statement.IndexOf('\n', i);
                i = end < 0 ? statement.Length : end + 1;
            }
            else if (string.CompareOrdinal(statement, i, "/*", 0, 2) == 0)
            {
                i = SkipBlockComment(statement, i);
            }
            else
            {
                break;
            }
        }

        int start = i;
        while (i < statement.Length && (char.IsLetterOrDigit(statement[i]) || statement[i] is '_' or '$')) i++;
        return statement[start..i].ToLowerInvariant() is "set" or "reset";
    }

    public SqlStatement BuildPageQuery(TablePageRequest request)
    {
        // On lines of its own for the same reason as the filter.
        string source = request.Query is null ? QuoteTable(request.Schema, request.Name) : $"(\n{request.Query}\n) as query";
        // On lines of its own, so that a comment at the end of the filter does not hide the rest.
        string where = request.Filter is null ? "" : $" where (\n{request.Filter}\n)";
        string order = request.OrderBy.Count == 0 ? "" : " order by " + OrderList(request.OrderBy);
        return new SqlStatement(string.Create(
            CultureInfo.InvariantCulture,
            $"select * from {source}{where}{order} limit {request.Limit} offset {request.Offset}"));
    }

    public string BuildTableQuery(TablePageRequest request)
    {
        string where = request.Filter is null ? "" : $"\nwhere {request.Filter}";
        string order = request.OrderBy.Count == 0 ? "" : "\norder by " + OrderList(request.OrderBy);
        return $"select *\nfrom {QuoteTable(request.Schema, request.Name)}{where}{order}";
    }

    /// <summary>The literals have no type, so the server reads them as the type of the column.</summary>
    public string BuildFilter(IReadOnlyList<(string Column, string Text)> values) =>
        string.Join(" and ", values.Select(v => $"{QuoteIdentifier(v.Column)} = {QuoteLiteral(v.Text)}"));

    /// <summary>With a backslash it becomes an E'' literal, which means the same whatever standard_conforming_strings is.</summary>
    internal static string QuoteLiteral(string text)
    {
        string quoted = "'" + text.Replace("'", "''") + "'";
        return text.Contains('\\') ? "E" + quoted.Replace("\\", "\\\\") : quoted;
    }

    private string OrderList(IReadOnlyList<SortColumn> columns) =>
        string.Join(", ", columns.Select(c => QuoteIdentifier(c.Name) + (c.Descending ? " desc" : "")));

    internal string QuoteTable(string? schema, string name) =>
        schema is null ? QuoteIdentifier(name) : QuoteIdentifier(schema) + "." + QuoteIdentifier(name);

    /// <summary>
    /// Lists the types known to survive the way to text and back. Others are left out on purpose: an
    /// inet loses its mask in .NET, money text depends on the server's locale, and so on.
    /// </summary>
    public string? FormatForEdit(ColumnInfo column, object value) => value switch
    {
        string s => s,
        bool b when column.DataTypeName == "boolean" => b ? "true" : "false", // bit(1) is a bool as well
        short or int or long or uint or float or double or Guid => ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture),
        decimal d when column.DataTypeName.StartsWith("numeric", StringComparison.Ordinal) => d.ToString(CultureInfo.InvariantCulture),
        // Npgsql reads the infinite dates as the extremes of the .NET types.
        DateTime d when d == DateTime.MaxValue => "infinity",
        DateTime d when d == DateTime.MinValue => "-infinity",
        DateOnly d when d == DateOnly.MaxValue => "infinity",
        DateOnly d when d == DateOnly.MinValue => "-infinity",
        // Without its offset, a timestamptz would be read in the time zone of the session.
        DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss.FFFFFF", CultureInfo.InvariantCulture) + (d.Kind == DateTimeKind.Utc ? "+00" : ""),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("HH:mm:ss.FFFFFF", CultureInfo.InvariantCulture),
        _ => null,
    };

    public bool AcceptsEmptyText(ColumnInfo column)
    {
        string type = column.DataTypeName;
        return type is "text" or "name" or "citext" || type.EndsWith(".citext", StringComparison.Ordinal)
            || type.StartsWith("character", StringComparison.Ordinal);
    }

    private static void Add(string script, int start, int end, List<SqlStatement> result)
    {
        while (start < end && char.IsWhiteSpace(script[start])) start++;
        while (end > start && char.IsWhiteSpace(script[end - 1])) end--;
        if (end > start)
        {
            result.Add(new SqlStatement(script[start..end], start));
        }
    }

    private static int SkipQuoted(string s, int i, char quote) => SkipQuoted(s, i, quote, false, out _);

    private static int SkipQuoted(string s, int i, char quote, bool escapes, out bool closed)
    {
        closed = false;
        i++;
        while (i < s.Length)
        {
            if (escapes && s[i] == '\\' && i + 1 < s.Length)
            {
                i += 2;
                continue;
            }
            if (s[i] == quote)
            {
                if (i + 1 < s.Length && s[i + 1] == quote)
                {
                    i += 2; // doubled quote is an escaped quote
                    continue;
                }
                closed = true;
                return i + 1;
            }
            i++;
        }
        return s.Length;
    }

    private static int SkipBlockComment(string s, int i) => SkipBlockComment(s, i, out _);

    private static int SkipBlockComment(string s, int i, out bool closed)
    {
        int depth = 1;
        i += 2;
        while (i < s.Length && depth > 0)
        {
            if (s[i] == '/' && i + 1 < s.Length && s[i + 1] == '*')
            {
                depth++;
                i += 2;
            }
            else if (s[i] == '*' && i + 1 < s.Length && s[i + 1] == '/')
            {
                depth--;
                i += 2;
            }
            else
            {
                i++;
            }
        }
        closed = depth == 0;
        return i;
    }

    private static bool TryReadDollarTag(string s, int i, out string tag)
    {
        tag = "";
        if (i > 0 && (char.IsLetterOrDigit(s[i - 1]) || s[i - 1] == '_'))
        {
            return false; // a $ inside an identifier
        }

        int j = i + 1;
        if (j < s.Length && char.IsDigit(s[j]))
        {
            return false; // a positional parameter such as $1
        }

        while (j < s.Length && (char.IsLetterOrDigit(s[j]) || s[j] == '_')) j++;
        if (j < s.Length && s[j] == '$')
        {
            tag = s[i..(j + 1)];
            return true;
        }
        return false;
    }
}
