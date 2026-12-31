using BeharDB.Providers.Abstractions;

namespace BeharDB.Core.Tests;

public class StructureComparisonTests
{
    private readonly TableStructure _table = new(new DesignTarget("app", 1, "user", "shop", 2, 63), "orders", 3, "user", null,
        [new(1, "id", "bigint", false, 1, null, null, null), new(2, "note", "text", true, 0, null, null, null)],
        [new(7, "orders_pkey", "PRIMARY KEY (id)", true)], ["view v"]);

    [Fact]
    public void Says_what_was_added_removed_renamed_and_changed()
    {
        var after = _table with
        {
            Owner = "clerk",
            Columns = [_table.Columns[0] with { Name = "key" }, new(3, "total", "numeric", true, 0, "0", null, null)],
            Constraints = [_table.Constraints[0] with { Definition = "PRIMARY KEY (key)" }],
            Dependencies = [],
        };
        Assert.Equal(
        [
            "Owner: user → clerk", "Column renamed: id → key", "Column removed: note", "Column added: total numeric, nullable, default 0",
            "Constraint orders_pkey: PRIMARY KEY (id) → PRIMARY KEY (key)", "No longer a dependency: view v",
        ], StructureComparison.Describe(_table, after));
        Assert.Empty(StructureComparison.Describe(_table, _table));
    }

    [Fact]
    public void Recognises_another_table_with_the_same_name() =>
        Assert.Contains("Another table", Assert.Single(StructureComparison.Describe(_table, _table with { RelationId = 4 })));
}
