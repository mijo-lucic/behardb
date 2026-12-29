using BeharDB.Providers.Abstractions;

namespace BeharDB.Providers.PostgreSql;

public sealed partial class PostgreSqlDialect
{
    /// <summary>
    /// Walk the statement one query at a time. A parenthesized expression is one token in its
    /// parent, so its commas, joins and aliases cannot change the surrounding query's scope.
    /// </summary>
    private sealed class CompletionScopeReader(CancellationToken ct)
    {
        public CompletionTarget? Target { get; private set; }
        public string Clause { get; private set; } = "";
        public IReadOnlyList<RelationReference> Sources { get; private set; } = [];
        public IReadOnlyList<string> CteNames { get; private set; } = [];

        public void Read(List<Token> tokens)
        {
            int index = 0;
            if (Group(tokens, ref index, 0) is { } statement)
                ReadQuery(statement, new(), []);
        }

        // Unclosed groups extend to the end of the statement while typing.
        private List<Token>? Group(List<Token> tokens, ref int index, int depth)
        {
            if (depth > 64) return null;
            var result = new List<Token>();
            while (index < tokens.Count)
            {
                ct.ThrowIfCancellationRequested();
                var token = tokens[index++];
                if (token.Word == ")" && depth > 0) break;
                if (token.Word == "(")
                {
                    var inner = Group(tokens, ref index, depth + 1);
                    if (inner == null) return null;
                    token = token with { Group = inner, ContainsCaret = inner.Any(t => t.ContainsCaret) };
                }
                result.Add(token);
            }
            return result;
        }

        private static string Word(List<Token> tokens, int i) => i < tokens.Count ? tokens[i].Word : "";

        private IReadOnlyList<ProjectedColumn> ReadQuery(List<Token> tokens, Dictionary<string, RelationReference> ctes,
            IReadOnlyList<RelationReference> outer, RelationReference? recursive = null)
        {
            ct.ThrowIfCancellationRequested();
            int i = 0;
            if (Word(tokens, i) == "with")
            {
                // Each WITH introduces its own namespace. A definition can see earlier siblings.
                ctes = new(ctes);
                i++;
                bool isRecursive = Word(tokens, i) == "recursive";
                if (isRecursive) i++;
                do
                {
                    if (i >= tokens.Count || tokens[i++].Name is not { } name) return [];
                    var names = ReadColumnAliases(tokens, ref i);
                    if (Word(tokens, i++) != "as") return [];
                    if (Word(tokens, i) == "not") i++;
                    if (Word(tokens, i) == "materialized") i++;
                    if (i >= tokens.Count || tokens[i++].Group is not { } body) return [];

                    var definition = new RelationReference(null, name, null) { Projection = [], ColumnAliases = names };
                    var output = ReadQuery(body, ctes, outer, isRecursive ? definition : null);
                    ctes[name] = definition with { Projection = output };
                    if (Word(tokens, i) != ",") break;
                    i++;
                } while (true);
            }

            // Set operations expose the first branch's names. Give recursive references a
            // finite snapshot of that branch, never a link back to their own projection.
            IReadOnlyList<ProjectedColumn>? first = null;
            while (i < tokens.Count)
            {
                int end = i;
                while (end < tokens.Count && tokens[end].Word is not ("union" or "except" or "intersect")) end++;
                var branch = tokens.GetRange(i, end - i);
                if (first == null || branch.Any(t => t.ContainsCaret))
                {
                    var output = branch is [{ Group: { } subquery }]
                        ? ReadQuery(subquery, ctes, outer)
                        : ReadBlock(branch, ctes, outer);
                    first ??= output;
                }
                if (recursive != null && end < tokens.Count)
                {
                    ctes = new(ctes) { [recursive.Name] = recursive with { Projection = first } };
                    recursive = null;
                }
                i = end + 1;
                if (Word(tokens, i) is "all" or "distinct") i++;
            }
            return first ?? [];
        }

        private IReadOnlyList<ProjectedColumn> ReadBlock(List<Token> tokens, Dictionary<string, RelationReference> ctes,
            IReadOnlyList<RelationReference> outer)
        {
            var local = new List<RelationReference>();
            string clause = "";
            bool inFrom = false;
            List<Token>? nested = null;
            CompletionTarget? target = null;
            for (int i = 0; i < tokens.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var token = tokens[i];
                string word = token.Word;
                if (token.ContainsCaret)
                {
                    // Delay expression subqueries until we've seen the parent's later FROM.
                    nested = EnclosingQuery(token);
                    string previous = i > 0 ? tokens[i - 1].Word : "";
                    if (nested == null)
                    {
                        Clause = clause;
                        target = previous != "as" && clause is "select" or "where" or "on" or "by" or "set" or "having" or "returning" or "values"
                            ? CompletionTarget.Column : CompletionTarget.Keyword;
                    }
                    if (clause == "on") break;
                    continue;
                }

                if (word == "from") inFrom = true;
                if (word is "where" or "group" or "order" or "limit" or "returning" or "having") inFrom = false;
                if (word is "from" or "join" or "update" or "into" || (word == "," && inFrom))
                {
                    clause = word == "," ? "from" : word;
                    int next = i + 1;
                    bool lateral = Word(tokens, next) == "lateral";
                    if (lateral) next++;
                    if (Word(tokens, next) == "<caret>")
                    {
                        Target = CompletionTarget.Relation;
                        Clause = clause;
                        CteNames = word is "update" or "into" ? [] : ctes.Keys.ToArray();
                        return [];
                    }
                    var source = ReadSource(tokens, ref next, ctes, lateral ? Visible(local, outer) : outer);
                    if (source != null) local.Add(source);
                    i = next - 1;
                }
                else if (word is "left" or "right" && Word(tokens, i + 1) == "(")
                    continue; // LEFT(text, n) and RIGHT(text, n) aren't join clauses.
                else if (word != "as" && IsBoundary(word)) clause = word;
            }

            if (nested != null) ReadQuery(nested, ctes, Visible(local, outer));
            else if (target != null)
            {
                Target = target;
                Sources = Visible(local, outer);
            }
            return Project(tokens, local);
        }

        private static List<Token>? EnclosingQuery(Token token)
        {
            while (token.Group is { } group)
            {
                if (Word(group, 0) is "select" or "with" or "values") return group;
                token = group.FirstOrDefault(t => t.ContainsCaret);
            }
            return null;
        }

        private static IReadOnlyList<RelationReference> Visible(List<RelationReference> local, IReadOnlyList<RelationReference> outer)
        {
            var names = local.Select(s => s.VisibleName).ToHashSet();
            return [.. local, .. outer.Where(s => !names.Contains(s.VisibleName))
                .Select(s => s with { OuterLevels = s.OuterLevels + 1 })];
        }

        private RelationReference? ReadSource(List<Token> tokens, ref int i, Dictionary<string, RelationReference> ctes,
            IReadOnlyList<RelationReference> outer)
        {
            if (i >= tokens.Count) return null;
            RelationReference source;
            if (tokens[i].Group is { } derived)
            {
                i++;
                source = new(null, "", null) { Projection = ReadQuery(derived, ctes, outer) };
            }
            else
            {
                if (tokens[i].Name is not { } name || IsBoundary(tokens[i].Word)) return null;
                i++;
                string? schema = null;
                if (Word(tokens, i) == "." && i + 1 < tokens.Count && tokens[i + 1].Name is { } table)
                {
                    schema = name;
                    name = table;
                    i += 2;
                }
                if (Word(tokens, i) == "(")
                {
                    // A table function isn't a catalog relation with the same name.
                    i++;
                    source = new(schema, name, null) { Projection = [] };
                }
                else source = schema == null && ctes.TryGetValue(name, out var cte) ? cte : new(schema, name, null);
            }

            if (Word(tokens, i) == "as") i++;
            if (i >= tokens.Count || tokens[i].Name is not { } alias || IsBoundary(tokens[i].Word)) return source;
            i++;
            var aliases = ReadColumnAliases(tokens, ref i);
            if (aliases.Count == 0) return source with { Alias = alias };
            return source with
            {
                Alias = alias,
                ColumnAliases = [.. aliases, .. source.ColumnAliases.Skip(aliases.Count)]
            };
        }

        private static IReadOnlyList<string> ReadColumnAliases(List<Token> tokens, ref int i)
        {
            if (i >= tokens.Count || tokens[i].Group is not { } columns) return [];
            i++;
            return columns.Where(t => t.Name != null).Select(t => t.Name!).ToArray();
        }

        private static IReadOnlyList<ProjectedColumn> Project(List<Token> tokens, List<RelationReference> sources)
        {
            if (Word(tokens, 0) == "values" && tokens.Count > 1 && tokens[1].Group is { } row)
                return Enumerable.Range(1, row.Count(t => t.Word == ",") + 1).Select(n => new ProjectedColumn($"column{n}")).ToArray();

            int start = tokens.FindIndex(t => t.Word == "returning");
            if (start < 0) start = tokens.FindIndex(t => t.Word == "select");
            if (start < 0) return [];
            start++;
            if (Word(tokens, start) is "distinct" or "all")
            {
                start++;
                if (Word(tokens, start) == "on" && Word(tokens, start + 1) == "(") start += 2;
            }
            var result = new List<ProjectedColumn>();
            for (int i = start; i <= tokens.Count; i++)
            {
                string word = Word(tokens, i);
                if (word is not ("" or "," or "from" or "where" or "group" or "order" or "limit" or "having" or "window" or "offset")) continue;
                if (i > start)
                {
                    var expression = tokens.GetRange(start, i - start);
                    if (expression is [{ Word: "*" }])
                        result.AddRange(sources.Select(s => new ProjectedColumn(null, s)));
                    else if (expression is [{ Name: { } qualifier }, { Word: "." }, { Word: "*" }])
                        result.Add(new(null, sources.FirstOrDefault(s => s.VisibleName == qualifier)));
                    else if (expression is [{ Name: { } schema }, { Word: "." }, { Name: { } name }, { Word: "." }, { Word: "*" }])
                        result.Add(new(null, sources.FirstOrDefault(s => s.Schema == schema && s.Name == name && s.Alias == null)));
                    else result.Add(new(OutputName(expression)));
                }
                if (word != ",") break;
                start = i + 1;
            }
            return result;
        }

        // Keep a position for expressions without a reliable name so a column list can name them.
        private static string? OutputName(List<Token> expression)
        {
            var last = expression[^1];
            if (expression.Count == 1) return last.Name;
            var previous = expression[^2];
            if (previous.Word == "as") return last.Name;
            if (last.Name != null && last.Word != "end" &&
                (previous.Name != null || previous.Word is "(" or "<literal>" || char.IsDigit(previous.Word[0])))
                return last.Name;
            if (last.Word == "(" && previous.Word is "filter" or "over")
            {
                int call = expression.FindIndex(t => t.Word == "(");
                return call > 0 ? expression[call - 1].Name : null;
            }
            if (last.Word == "(" && previous.Name != null) return previous.Name;
            for (int i = 1; i < expression.Count; i += 2)
            {
                if (expression[i].Word == ":" && Word(expression, i + 1) == ":") return expression[i - 1].Name;
                if (expression[i].Word != ".") return null;
            }
            return last.Name;
        }
    }
}
