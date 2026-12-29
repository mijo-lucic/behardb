using BeharDB.Providers.Abstractions;

namespace BeharDB.Providers.PostgreSql;

public sealed partial class PostgreSqlDialect
{
    // Keep quoted identifiers distinct from keywords, including "from" and "as".
    private readonly record struct Token(string Word, string? Name, int Start, int End)
    {
        public List<Token>? Group { get; init; }
        public bool ContainsCaret { get; init; }
    }

    public CompletionContext? GetCompletionContext(string script, int caret, CancellationToken ct)
    {
        if (caret < 0 || caret > script.Length || Tokenize(script, caret, ct) is not { } tokens)
        {
            return null;
        }

        int index = tokens.FindIndex(t => t.End > caret || (t.End == caret && t.Name != null));
        if (index < 0) index = tokens.Count;
        int start = caret, length = 0;
        bool quoted = false;
        string prefix = "";
        if (index < tokens.Count && tokens[index] is { Name: not null } current && current.Start <= caret
            && (current.Start < caret || !IsBoundary(current.Word)))
        {
            start = current.Start;
            length = current.End - start;
            quoted = script[start] == '"';
            prefix = script[start..caret];
            if (quoted && prefix.Length > 0)
            {
                // A closing quote is part of the replacement span, not the search prefix.
                prefix = caret == current.End ? current.Name : prefix[1..].Replace("\"\"", "\"");
            }
            tokens.RemoveAt(index);
        }

        // Interpret the dot according to its clause, not just the preceding word.
        string? qualifier = null;
        if (index > 0 && tokens[index - 1].Word == ".")
        {
            if (index < 2 || tokens[index - 2].Name is not { } name ||
                (index >= 3 && tokens[index - 3].Word == ".")) return null;
            qualifier = name;
            index -= 2;
            tokens.RemoveRange(index, 2);
        }
        string previous = index > 0 ? tokens[index - 1].Word : "";
        string beforePrevious = index > 1 ? tokens[index - 2].Word : "";
        bool hasArguments = index < tokens.Count && tokens[index].Word == "(";
        tokens.Insert(index, new Token("<caret>", null, caret, caret) { ContainsCaret = true });

        var scope = new CompletionScopeReader(ct);
        scope.Read(tokens);
        if (scope.Target == null && previous != "with") return null;
        var target = scope.Target ?? CompletionTarget.Keyword;
        bool keywordPosition = !quoted && qualifier == null;
        bool functions = target switch
        {
            CompletionTarget.Column => scope.Clause != "set" || previous is not ("set" or ","),
            CompletionTarget.Relation => scope.Clause is "from" or "join",
            _ => false
        };
        return new(start, length, prefix, quoted, qualifier, target, scope.Sources)
        {
            CommonTableExpressions = scope.CteNames,
            Keywords = keywordPosition ? KeywordsFor(scope.Clause, previous, beforePrevious, target) : [],
            AllowFunctions = functions,
            BuiltIns = functions && !quoted ? BuiltInsFor(qualifier) : [],
            HasArgumentList = hasArguments
        };
    }

    private static bool IsBoundary(string word) => word is
        "select" or "from" or "join" or "left" or "right" or "full" or "inner" or "cross" or "natural"
        or "outer" or "on" or "using" or "where" or "order" or "group" or "by" or "having" or "limit"
        or "offset" or "fetch" or "for" or "returning" or "set" or "update" or "insert" or "into"
        or "as" or "values" or "union" or "except" or "intersect" or "window" or "with" or "lateral";

    // Retain both sides of the caret, including FROM clauses later in the statement.
    private static List<Token>? Tokenize(string sql, int caret, CancellationToken ct)
    {
        var tokens = new List<Token>();
        for (int i = 0; i < sql.Length;)
        {
            ct.ThrowIfCancellationRequested();
            int start = i;
            char c = sql[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == ';')
            {
                if (i >= caret) break;
                tokens.Clear();
                i++;
                continue;
            }

            char next = i + 1 < sql.Length ? sql[i + 1] : '\0';
            if (c == '-' && next == '-')
            {
                int end = sql.IndexOf('\n', i);
                if (caret >= i + 2 && (end < 0 || caret <= end)) return null;
                i = end < 0 ? sql.Length : end + 1;
                continue;
            }
            if (c == '/' && next == '*')
            {
                i = SkipBlockComment(sql, i, out bool closed);
                if (caret >= start + 2 && (caret < i || !closed)) return null;
                continue;
            }

            bool escapes = c is 'E' or 'e' && next == '\'';
            if (c == '\'' || escapes)
            {
                i = SkipQuoted(sql, escapes ? i + 1 : i, '\'', escapes, out bool closed);
                if (caret > start && (caret < i || !closed)) return null;
            }
            else if (c == '$' && TryReadDollarTag(sql, i, out string tag))
            {
                int end = sql.IndexOf(tag, i + tag.Length, StringComparison.Ordinal);
                i = end < 0 ? sql.Length : end + tag.Length;
                if (caret > start && (caret < i || end < 0)) return null;
            }
            else if (c == '"')
            {
                i = SkipQuoted(sql, i, c, false, out bool closed);
                // An unfinished quote must never let acceptance erase the rest of the script.
                if (!closed && caret > start) i = Math.Min(i, caret);
                string name = sql[(start + 1)..(closed ? i - 1 : i)].Replace("\"\"", "\"");
                tokens.Add(new Token("<quoted>", name, start, i));
                continue;
            }
            else if (char.IsLetter(c) || c == '_')
            {
                i++;
                while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] is '_' or '$')) i++;
                string name = sql[start..i].ToLowerInvariant();
                tokens.Add(new Token(name, name, start, i));
                continue;
            }
            else
            {
                tokens.Add(new Token(c.ToString(), null, start, ++i));
                continue;
            }
            tokens.Add(new Token("<literal>", null, start, i));
        }
        return tokens;
    }
}
