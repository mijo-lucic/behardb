using BeharDB.Providers.Abstractions;

namespace BeharDB.Core;

public sealed record CompletionItem(string Name, string Kind, string? Source, string InsertText)
{
    public int CaretBack { get; init; }
    public string? Description { get; init; }
    public int Priority { get; init; }
}

public sealed record CompletionResult(int Start, int Length, IReadOnlyList<CompletionItem> Items);

/// <summary>One query tab and one connected metadata source. Discard on catalog changes.</summary>
public sealed class SqlCompletionService(ICompletionDialect dialect, ICompletionMetadata? metadata) : IDisposable
{
    public bool HasCatalog => metadata != null;

    private readonly CancellationTokenSource _lifetime = new();
    private readonly Cache<string, IReadOnlyList<CompletionFunction>> _functions = new();
    private readonly Cache<string, IReadOnlyList<string>> _paths = new();
    private readonly Cache<string, IReadOnlyList<DbObjectNode>> _objects = new();
    private readonly Cache<DbObjectNode, IReadOnlyList<string>> _columns = new();

    public async Task<CompletionResult?> CompleteAsync(string sql, int caret, bool automatic, CancellationToken ct)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
        request.CancelAfter(TimeSpan.FromSeconds(5));
        var token = request.Token;
        var context = dialect.GetCompletionContext(sql, caret, token);
        if (context is null || (automatic && context.Prefix.Length < 2 && context.Qualifier is null))
            return null;

        var items = new List<CompletionItem>();
        if (context.Target == CompletionTarget.Relation)
            await AddRelationsAsync(context, items, token).ConfigureAwait(false);
        else if (context.Target == CompletionTarget.Column)
            await AddColumnsAsync(context, items, token).ConfigureAwait(false);

        AddKeywords(context, sql, automatic, items);
        if (context.AllowFunctions && (context.Qualifier == null || !context.Sources.Any(s => s.VisibleName == context.Qualifier)))
            await AddFunctionsAsync(context, items, token).ConfigureAwait(false);

        token.ThrowIfCancellationRequested();
        var ranked = items.OrderByDescending(i => i.Name.Length == context.Prefix.Length)
            .ThenByDescending(i => i.Kind == "CTE")
            .ThenBy(i => i.Priority)
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Source, StringComparer.Ordinal)
            .ThenBy(i => i.Name, StringComparer.Ordinal)
            .Take(100).ToArray();
        return new(context.Start, context.Length, ranked);
    }

    private static void AddKeywords(CompletionContext context, string sql, bool automatic, List<CompletionItem> items)
    {
        var following = sql.AsSpan(context.Start + context.Length).TrimStart();
        int priority = 1;
        foreach (var keyword in context.Keywords)
        {
            if (!Matches(keyword, context)) continue;
            string insert = keyword;
            int space = keyword.IndexOf(' ');
            if (space >= 0 && following.StartsWith(keyword.AsSpan(space + 1), StringComparison.OrdinalIgnoreCase))
                insert = keyword[..space];
            if (automatic && insert.Equals(context.Prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (context.Prefix.Any(char.IsLower) && !context.Prefix.Any(char.IsUpper)) insert = insert.ToLowerInvariant();
            items.Add(new(keyword, "Keyword", null, insert) { Priority = priority++ });
        }
    }

    private async Task AddFunctionsAsync(CompletionContext context, List<CompletionItem> items, CancellationToken ct)
    {
        IReadOnlyList<CompletionFunction> catalog = [];
        if (metadata != null)
        {
            try
            {
                catalog = await _functions.GetAsync(context.Qualifier ?? "",
                    t => metadata.GetCompletionFunctionsAsync(context.Qualifier, t), _lifetime.Token, ct).ConfigureAwait(false);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                // Keep local vocabulary and previously resolved names if function discovery fails.
            }
        }

        bool MatchesFunction(CompletionFunction f) =>
            (context.Target != CompletionTarget.Relation || f.ReturnsSet) && Matches(f.Name, context);
        var common = context.BuiltIns.Where(MatchesFunction)
            .Select((function, index) => (function, index)).ToDictionary(pair => pair.function.Name);
        bool hasSystemCatalog = catalog.Any(f => f.Schema == dialect.SystemFunctionSchema);
        foreach (var overloads in catalog.Where(MatchesFunction).GroupBy(f => (f.Schema, f.Name)))
        {
            var function = overloads.First();
            int priority = function.Schema == dialect.SystemFunctionSchema && common.Remove(function.Name, out var match)
                ? match.index : context.BuiltIns.Count;
            var signatures = overloads.Select(f => f.Signature).OfType<string>().Distinct().ToArray();
            string? description = signatures.Length == 0 ? null : string.Join(Environment.NewLine, signatures.Take(6));
            if (signatures.Length > 6) description += $"{Environment.NewLine}+ {signatures.Length - 6} more overloads";
            AddFunction(function, overloads.Any(f => f.HasArguments), priority, description);
        }
        // Respect the connected server's version and grants. SQL forms like COALESCE
        // have no catalog entry, so they remain available even with a live catalog.
        foreach (var (function, index) in common.Values)
            if (!hasSystemCatalog || function.Schema == null)
                AddFunction(function, function.HasArguments, index, null);

        void AddFunction(CompletionFunction function, bool arguments, int priority, string? description)
        {
            string call = context.Quoted || function.RequiresQuotes ? dialect.QuoteIdentifier(function.Name) : function.Name;
            if (context.Qualifier == null && function.Schema is { } schema && schema != dialect.SystemFunctionSchema)
                call = dialect.QuoteIdentifier(schema) + "." + call;
            if (!context.HasArgumentList) call += "()";
            items.Add(new(function.Name, "Function", function.Schema, call)
            {
                CaretBack = arguments && !context.HasArgumentList ? 1 : 0,
                Description = description,
                Priority = context.Keywords.Count + 1 + priority
            });
        }
    }

    private async Task AddRelationsAsync(CompletionContext context, List<CompletionItem> items, CancellationToken ct)
    {
        var ctes = context.CommonTableExpressions.ToHashSet();
        if (context.Qualifier is null)
            foreach (var name in ctes.Where(n => Matches(n, context)))
                items.Add(new(name, "CTE", null, dialect.QuoteIdentifier(name)));
        if (metadata == null) return;
        var schemas = await ChildrenAsync(null, ct).ConfigureAwait(false);
        if (context.Qualifier is null)
        {
            foreach (var schema in schemas.Where(s => Matches(s.Name, context)))
                items.Add(new(schema.Name, "Schema", null, dialect.QuoteIdentifier(schema.Name) + "."));
        }

        var lookup = await SchemasAsync(context.Qualifier, schemas, ct).ConfigureAwait(false);
        foreach (var schema in lookup)
        {
            foreach (var relation in await ChildrenAsync(schema, ct).ConfigureAwait(false))
            {
                if (!Matches(relation.Name, context)) continue;
                if (context.Qualifier is null && ctes.Contains(relation.Name)) continue;
                string insert = dialect.QuoteIdentifier(relation.Name);
                if (context.Qualifier is null) insert = dialect.QuoteIdentifier(schema.Name) + "." + insert;
                string kind = relation.Kind == DbObjectKind.MaterializedView ? "Materialized view" : relation.Kind.ToString();
                items.Add(new(relation.Name, kind, schema.Name, insert));
            }
        }
    }

    private async Task AddColumnsAsync(CompletionContext context, List<CompletionItem> items, CancellationToken ct)
    {
        var sources = context.Sources;
        if (context.Qualifier is { } qualifier)
        {
            var matches = sources.Where(s => s.Alias == qualifier).ToArray();
            if (matches.Length == 0)
                matches = sources.Where(s => s.Alias is null && s.Name == qualifier).ToArray();
            if (matches.Length != 1) return;
            sources = matches;
        }

        var columns = new List<(RelationReference Source, string Name)>();
        var resolved = new Dictionary<RelationReference, IReadOnlyList<string?>>(ReferenceEqualityComparer.Instance);
        foreach (var source in sources)
        {
            var names = await ResolveAsync(source, resolved, 0, ct).ConfigureAwait(false);
            foreach (var name in names)
                if (name != null && Matches(name, context)) columns.Add((source, name));
        }

        foreach (var group in columns.GroupBy(c => c.Name))
        {
            // A matching column in a nearer scope hides the outer unqualified name.
            int nearest = group.Min(c => c.Source.OuterLevels);
            var visible = group.Where(c => c.Source.OuterLevels == nearest).ToArray();
            // A qualifier distinguishes two sources, but cannot disambiguate duplicate
            // names in a single derived table (for example SELECT a.*, b.*).
            var distinct = visible.GroupBy(c => c.Source, ReferenceEqualityComparer.Instance)
                .Where(g => g.Count() == 1).Select(g => g.First());
            foreach (var (source, name) in distinct)
            {
                string insert = dialect.QuoteIdentifier(name);
                string label = source.VisibleName;
                if (context.Qualifier is null && visible.Length > 1 && source.VisibleName.Length != 0)
                {
                    string qualifierText = dialect.QuoteIdentifier(source.VisibleName);
                    if (source.Alias is null && source.Schema != null && sources.Count(s => s.VisibleName == source.Name) > 1)
                    {
                        label = source.Schema + "." + source.Name;
                        qualifierText = dialect.QuoteIdentifier(source.Schema) + "." + qualifierText;
                    }
                    insert = qualifierText + "." + insert;
                }
                items.Add(new(name, "Column", label, insert));
            }
        }
    }

    // Projections belong to this edit only. Only physical table metadata survives a keystroke.
    private async Task<IReadOnlyList<string?>> ResolveAsync(RelationReference source,
        Dictionary<RelationReference, IReadOnlyList<string?>> resolved, int depth, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (resolved.TryGetValue(source, out var existing)) return existing;
        if (depth > 64) return [];
        var names = new List<string?>();
        if (source.Projection is { } projection)
        {
            foreach (var output in projection)
            {
                if (output.Wildcard is { } star)
                {
                    var expanded = await ResolveAsync(star, resolved, depth + 1, ct).ConfigureAwait(false);
                    names.AddRange(expanded.Take(4096 - names.Count));
                }
                else names.Add(output.Name);
                // Repeated stars in chained CTEs can otherwise grow exponentially.
                if (names.Count >= 4096) break;
            }
        }
        else if (metadata != null)
        {
            var schemas = await ChildrenAsync(null, ct).ConfigureAwait(false);
            var lookup = await SchemasAsync(source.Schema, schemas, ct).ConfigureAwait(false);
            foreach (var schema in lookup)
            {
                var relations = await ChildrenAsync(schema, ct).ConfigureAwait(false);
                var relation = relations.FirstOrDefault(r => r.Name == source.Name);
                if (relation is null) continue;
                names.AddRange(await _columns.GetAsync(relation, t => metadata.GetCompletionColumnsAsync(relation, t),
                    _lifetime.Token, ct).ConfigureAwait(false));
                break; // First visible relation on the search path wins.
            }
        }

        for (int i = 0; i < source.ColumnAliases.Count; i++)
        {
            if (i < names.Count) names[i] = source.ColumnAliases[i];
            else names.Add(source.ColumnAliases[i]);
        }
        resolved[source] = names;
        return names;
    }

    private static bool Matches(string name, CompletionContext context) =>
        name.StartsWith(context.Prefix, context.Quoted ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    private Task<IReadOnlyList<DbObjectNode>> ChildrenAsync(DbObjectNode? schema, CancellationToken ct) =>
        _objects.GetAsync(schema?.Name ?? "", t => metadata!.GetChildrenAsync(schema, t), _lifetime.Token, ct);

    private async Task<IEnumerable<DbObjectNode>> SchemasAsync(string? schema, IReadOnlyList<DbObjectNode> schemas, CancellationToken ct)
    {
        if (schema != null) return schemas.Where(s => s.Name == schema);
        var path = await _paths.GetAsync("path", metadata!.GetSearchPathAsync, _lifetime.Token, ct).ConfigureAwait(false);
        return path.Join(schemas, name => name, s => s.Name, (_, s) => s);
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    // A keystroke cancels just its wait. The next prefix can reuse a pending catalog read.
    private sealed class Cache<TKey, TValue> where TKey : notnull
    {
        private readonly Dictionary<TKey, (long Start, Task<TValue> Read)> _entries = new();

        public Task<TValue> GetAsync(TKey key, Func<CancellationToken, Task<TValue>> load,
            CancellationToken lifetime, CancellationToken request)
        {
            request.ThrowIfCancellationRequested();
            lock (_entries)
            {
                if (!_entries.TryGetValue(key, out var entry) || entry.Read.IsCanceled || entry.Read.IsFaulted ||
                    Environment.TickCount64 - entry.Start > 60_000)
                {
                    entry = (Environment.TickCount64, ReadAsync(load, lifetime));
                    _entries[key] = entry;
                }
                return entry.Read.WaitAsync(request);
            }
        }

        private static async Task<TValue> ReadAsync(Func<CancellationToken, Task<TValue>> load, CancellationToken lifetime)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            return await load(timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
        }
    }
}
