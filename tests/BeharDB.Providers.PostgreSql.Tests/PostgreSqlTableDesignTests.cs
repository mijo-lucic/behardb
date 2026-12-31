using BeharDB.Providers.Abstractions;

namespace BeharDB.Providers.PostgreSql.Tests;

[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Integration")]
public class PostgreSqlTableDesignTests(PostgreSqlFixture fixture)
{
    private PostgreSqlProvider Provider => fixture.Provider;
    private ConnectionProfile Profile => fixture.Profile;

    private async Task RunAsync(string sql)
    {
        await using var session = await fixture.OpenSessionAsync();
        Assert.IsType<StatementCompleted>((await session.Queries.RunAsync(sql))[^1]);
    }

    [Fact]
    public async Task Create_reopen_add_and_rename_preserves_values_and_constraints()
    {
        await RunAsync("create schema design_shop");
        var start = await Provider.ReadStructureAsync(Profile, "design_shop", null);
        const string literal = @"a'); DROP TABLE design_shop.orders; --\b";
        var plan = Provider.PlanChanges(start, new("orders",
        [
            new(null, "key", "bigint", Identity: true, PrimaryKey: true),
            new(null, "group", "text", PrimaryKey: true, DefaultLiteral: literal),
            new(null, "code", "integer", Unique: true),
        ]));
        await Provider.ApplyChangesAsync(Profile, plan);
        await RunAsync("insert into design_shop.orders default values");
        await RunAsync("create table design_shop.other (id int references design_shop.orders(code))");
        await RunAsync("alter table design_shop.orders add column twice int generated always as (code * 2) stored");
        var table = await Provider.ReadStructureAsync(Profile, "design_shop", "orders");
        Assert.Equal([1, 2, 0, 0], table.Columns.Select(c => c.PrimaryKeyPosition));
        Assert.Equal("Identity by default", table.Columns[0].Generation);
        Assert.Equal("Generated stored", table.Columns[3].Generation);
        Assert.Contains(table.Constraints, c => c.Definition.Contains("UNIQUE"));
        Assert.Contains(table.Dependencies, s => s.Contains("other"));
        Assert.Empty(Provider.PlanChanges(table, table.ToDraft()).Steps);

        var draft = table.ToDraft();
        var changed = draft with { Columns = draft.Columns.SetItem(2, draft.Columns[2] with { Name = "new.code" })
            .Add(new(null, "status", "text", false, DefaultLiteral: "new")) };
        await Provider.ApplyChangesAsync(Profile, Provider.PlanChanges(table, changed));
        var after = await Provider.ReadStructureAsync(Profile, "design_shop", "orders");
        Assert.Equal(table.RelationId, after.RelationId);
        Assert.Equal(table.Columns[2].Id, after.Columns[2].Id);
        Assert.Equal("new.code", after.Columns[2].Name);
        Assert.Contains(after.Dependencies, s => s.Contains("other"));
        await using var observer = await fixture.OpenSessionAsync();
        var rows = await observer.Queries.RunAsync("select \"group\", status from design_shop.orders");
        Assert.Equal(new object?[] { literal, "new" }, Assert.Single(Assert.Single(rows.OfType<RowBatch>()).Rows));
    }

    [Fact]
    public async Task Rejected_second_step_rolls_back_first_and_stale_review_cannot_be_applied()
    {
        await RunAsync("create table public.design_rollback (a int)");
        var before = await Provider.ReadStructureAsync(Profile, "public", "design_rollback");
        var bad = Provider.PlanChanges(before, new("design_rollback",
            [new(1, "b", "integer"), new(null, "n", "integer", DefaultLiteral: "not an integer")]));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Provider.ApplyChangesAsync(Profile, bad));
        Assert.Contains("22P02", error.Message);
        Assert.True(before.Matches(await Provider.ReadStructureAsync(Profile, "public", "design_rollback")));
        var rename = Provider.PlanChanges(before, new("design_rollback", [new(1, "b", "integer")]));
        await RunAsync("alter table public.design_rollback add column extra text");
        await Assert.ThrowsAsync<StructureConflictException>(() => Provider.ApplyChangesAsync(Profile, rename));
        await RunAsync("drop table public.design_rollback");
        await RunAsync("create table public.design_rollback (a int)");
        await Assert.ThrowsAsync<StructureConflictException>(() => Provider.ApplyChangesAsync(Profile, rename));
    }

    [Fact]
    public async Task Rechecks_the_baseline_after_waiting_for_a_concurrent_writer()
    {
        await RunAsync("create table public.design_locked (a int)");
        var before = await Provider.ReadStructureAsync(Profile, "public", "design_locked");
        var plan = Provider.PlanChanges(before, new("design_locked", [new(1, "b", "integer")]));
        await using var writer = await fixture.OpenSessionAsync();
        await writer.Queries.RunAsync("begin");
        await writer.Queries.RunAsync("alter table public.design_locked add column concurrent_change text");
        var applying = Provider.ApplyChangesAsync(Profile, plan);
        await WaitForLockAsync(writer);
        await writer.Queries.RunAsync("commit");
        await Assert.ThrowsAsync<StructureConflictException>(() => applying);
        var after = await Provider.ReadStructureAsync(Profile, "public", "design_locked");
        Assert.Equal(["a", "concurrent_change"], after.Columns.Select(c => c.Name));
    }

    [Fact]
    public async Task Cancellation_during_lock_wait_preserves_the_table()
    {
        await RunAsync("create table public.design_cancel (a int)");
        var before = await Provider.ReadStructureAsync(Profile, "public", "design_cancel");
        var plan = Provider.PlanChanges(before, new("design_cancel", [new(1, "b", "integer")]));
        await using var writer = await fixture.OpenSessionAsync();
        await writer.Queries.RunAsync("begin");
        await writer.Queries.RunAsync("lock table public.design_cancel in access exclusive mode");
        using var request = new CancellationTokenSource();
        var applying = Provider.ApplyChangesAsync(Profile, plan, request.Token);
        await WaitForLockAsync(writer);
        request.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => applying);
        await writer.Queries.RunAsync("rollback");
        Assert.True(before.Matches(await Provider.ReadStructureAsync(Profile, "public", "design_cancel")));
    }

    private static async Task WaitForLockAsync(IDbSession writer)
    {
        for (int i = 0; i < 100; i++)
        {
            var result = await writer.Queries.RunAsync(
                "select exists (select from pg_locks where not granted and pg_backend_pid() = any(pg_blocking_pids(pid)))");
            if (Assert.Single(result.OfType<RowBatch>()).Rows[0][0] is true) return;
            await Task.Delay(20);
        }
        Assert.Fail("Apply did not wait for the writer's table lock.");
    }

    [Fact]
    public async Task Read_only_and_partitioned_tables_are_inspectable_and_modified_SQL_is_rejected()
    {
        await RunAsync("create table public.design_part (id int) partition by range (id)");
        var part = await Provider.ReadStructureAsync(Profile, "public", "design_part");
        Assert.NotNull(part.InspectionReason);
        Assert.Throws<InvalidOperationException>(() => Provider.PlanChanges(part, part.ToDraft()));
        var profile = Profile with { ReadOnly = true };
        var schema = await Provider.ReadStructureAsync(profile, "public", null);
        var plan = Provider.PlanChanges(schema, new("design_blocked", [new(null, "id", "integer")]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Provider.ApplyChangesAsync(profile, plan));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Provider.ApplyChangesAsync(Profile, plan with { Steps = [new("changed", "select 1")] }));
    }
}
