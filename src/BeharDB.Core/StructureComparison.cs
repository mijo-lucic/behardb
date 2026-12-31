using BeharDB.Providers.Abstractions;

namespace BeharDB.Core;

/// <summary>Says in words what another session changed in a table since its design was read.</summary>
public static class StructureComparison
{
    public static IReadOnlyList<string> Describe(TableStructure before, TableStructure after)
    {
        var lines = new List<string>();
        if (before.RelationId != after.RelationId)
        {
            lines.Add("Another table has this name now.");
        }
        Changed("Owner", before.Owner, after.Owner);
        Changed("Comment", before.Comment, after.Comment);
        Compare("Column", before.Columns, after.Columns, c => c.Id, c => c.Name, Describe);
        Compare("Constraint", before.Constraints, after.Constraints, c => c.Id, c => c.Name,
            c => c.Definition + (c.Validated ? "" : " (not validated)"));
        foreach (string added in after.Dependencies.Except(before.Dependencies)) lines.Add($"New dependency: {added}");
        foreach (string removed in before.Dependencies.Except(after.Dependencies)) lines.Add($"No longer a dependency: {removed}");
        if (lines.Count == 0 && !before.Matches(after)) lines.Add("The connection, its role or what depends on the table changed.");
        return lines;

        void Changed(string what, string? old, string? now)
        {
            if (old != now) lines.Add($"{what}: {old ?? "none"} → {now ?? "none"}");
        }

        void Compare<T, TKey>(string what, IEnumerable<T> old, IEnumerable<T> now, Func<T, TKey> key, Func<T, string> name,
            Func<T, string> describe) where TKey : notnull
        {
            var current = now.ToDictionary(key);
            foreach (var item in old)
            {
                if (!current.Remove(key(item), out var match)) lines.Add($"{what} removed: {name(item)}");
                else if (name(item) != name(match)) lines.Add($"{what} renamed: {name(item)} → {name(match)}");
                else if (describe(item) != describe(match)) lines.Add($"{what} {name(item)}: {describe(item)} → {describe(match)}");
            }
            lines.AddRange(current.Values.Select(item => $"{what} added: {name(item)} {describe(item)}"));
        }
    }

    private static string Describe(StructureColumn column) => string.Join(", ", new[]
    {
        column.Type, column.Nullable ? "nullable" : "not null", column.Generation,
        column.DefaultExpression is null ? null : $"default {column.DefaultExpression}",
        column.PrimaryKeyPosition > 0 ? $"primary key {column.PrimaryKeyPosition}" : null, column.Comment,
    }.Where(t => !string.IsNullOrEmpty(t)));
}
