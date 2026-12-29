using BeharDB.Providers.Abstractions;

namespace BeharDB.Providers.PostgreSql.Tests;

[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Integration")]
public class PostgreSqlTableWriterTests(PostgreSqlFixture fixture)
{
    private ISqlDialect Dialect => fixture.Provider.Dialect;

    private static async Task Run(IDbSession session, params string[] statements)
    {
        foreach (string sql in statements)
        {
            var events = await session.Queries.RunAsync(sql);
            Assert.False(events[^1] is QueryFailed, $"{sql}: {(events[^1] as QueryFailed)?.Message}");
        }
    }

    private static async Task<(IReadOnlyList<ColumnInfo> Columns, List<object?[]> Rows)> Read(IDbSession session, string sql)
    {
        var events = await session.Queries.RunAsync(sql);
        Assert.IsType<StatementCompleted>(events[^1]);
        return (events.OfType<ResultSetStarted>().Single().Columns, events.OfType<RowBatch>().SelectMany(b => b.Rows).ToList());
    }

    private static async Task<object?> Scalar(IDbSession session, string sql) => (await Read(session, sql)).Rows[0][0];

    /// <summary>One loaded row of a table, from which a test makes changes.</summary>
    private sealed record Loaded(IReadOnlyList<ColumnInfo> Columns, object?[] Values)
    {
        public LoadedValue this[string column]
        {
            get
            {
                int i = Columns.ToList().FindIndex(c => c.Name == column);
                return new LoadedValue(Columns[i], Values[i]);
            }
        }
    }

    private static async Task<Loaded> Load(IDbSession session, string sql)
    {
        var (columns, rows) = await Read(session, sql);
        return new Loaded(columns, Assert.Single(rows));
    }

    private async Task<IDbSession> ItemsAsync()
    {
        var session = await fixture.OpenSessionAsync();
        await Run(session,
            "drop table if exists items",
            "create table items (id int primary key, name varchar(5) unique, n int default 7 check (n < 100))",
            "insert into items values (1, 'one', 1), (2, 'two', 2), (3, 'three', null)");
        return session;
    }

    private static Task<SaveFailure?> Save(IDbSession session, string table, params RowChange[] rows) =>
        session.Writer.SaveAsync(new TableChanges("public", table, rows));

    private static Task<Loaded> Item(IDbSession session, int id) => Load(session, $"select * from items where id = {id}");

    private static async Task<string> Items(IDbSession session) =>
        (string)(await Scalar(session, "select string_agg(concat_ws(':', id, coalesce(name, '-'), coalesce(n::text, '-')), ' ' order by id) from items"))!;

    // ---- values ----

    /// <summary>Loads a value, saves it to another row through its edit text and compares the two on the server.</summary>
    [Theory]
    [InlineData("smallint", "-5")]
    [InlineData("bigint", "9223372036854775807")]
    [InlineData("numeric(10,2)", "1234.50")]
    [InlineData("numeric", "-0.000000001")]
    [InlineData("numeric", "NaN", true)]
    [InlineData("numeric", "0.12345678901234567890123456789012345", true)] // more digits than a decimal holds
    [InlineData("real", "0.1")]
    [InlineData("double precision", "0.1")]
    [InlineData("double precision", "1e300")]
    [InlineData("double precision", "-Infinity")]
    [InlineData("double precision", "NaN")]
    [InlineData("boolean", "true")]
    [InlineData("text", "it's; \"quoted\" \\ and\r\ntwo lines")]
    [InlineData("text", "")]
    [InlineData("text", "NULL")]
    [InlineData("char(5)", "ab")]
    [InlineData("varchar(5)", "żółty")]
    [InlineData("uuid", "a0eebc99-9c0b-4ef8-bb6d-6bb9bd380a11")]
    [InlineData("date", "2026-12-28")]
    [InlineData("date", "infinity")]
    [InlineData("time", "13:05:09.123456")]
    [InlineData("timestamp", "2026-12-28 13:05:09.123456")]
    [InlineData("timestamp", "-infinity")]
    [InlineData("timestamptz", "2026-07-01 00:00:00+02")]
    [InlineData("timestamptz", "infinity")]
    [InlineData("json", "{\"a\":  1}")]
    [InlineData("jsonb", "{\"a\": [1, null]}")]
    [InlineData("xml", "<a>1</a>")]
    [InlineData("oid", "4000000000")]
    [InlineData("bytea", "\\x00ff", true)]
    [InlineData("int[]", "{1,2}", true)]
    [InlineData("interval", "1 day", true)]
    [InlineData("money", "12.34", true)]
    [InlineData("inet", "10.0.0.1/8", true)]
    [InlineData("bit(1)", "1", true)]
    [InlineData("timetz", "13:05:09+02", true)]
    public async Task Value_survives_the_way_to_text_and_back_or_is_not_offered_for_editing(string type, string value, bool viewOnly = false)
    {
        await using var session = await fixture.OpenSessionAsync();
        await Run(session,
            "set timezone = 'America/New_York'", // a timestamptz must not depend on it
            "drop table if exists typed",
            $"create table typed (id int primary key, v {type}, w {type})",
            $"insert into typed (id, v) values (1, $q${value}$q$)");
        var row = await Load(session, "select * from typed");

        string? text = row["v"].Value is UnreadableValue ? null : Dialect.FormatForEdit(row["v"].Column, row["v"].Value!);
        if (viewOnly)
        {
            Assert.Null(text);
            return;
        }

        // "v" is compared with what was loaded, "w" is written.
        Assert.Null(await Save(session, "typed", new RowUpdate([row["id"]], [row["v"], row["w"]], [new NewValue("w", text)])));

        Assert.Equal(true, await Scalar(session, "select v::text = w::text from typed"));
    }

    [Fact]
    public async Task Enum_domain_and_quoted_names_can_be_saved_and_used_as_a_key()
    {
        await using (var creator = await fixture.OpenSessionAsync())
        {
            await Run(creator,
                "drop table if exists \"Odd \"\"Name\"",
                "drop type if exists mood",
                "drop domain if exists short_text",
                "create type mood as enum ('ok', 'bad')",
                "create domain short_text as varchar(3)",
                "create table \"Odd \"\"Name\" (\"Key; 1\" mood, at timestamptz, d short_text, primary key (\"Key; 1\", at))",
                "insert into \"Odd \"\"Name\" values ('ok', '2026-01-02 03:04:05.6+00', 'abc')");
        }
        await using var session = await fixture.OpenSessionAsync();
        var row = await Load(session, "select * from \"Odd \"\"Name\"");

        var failure = await Save(session, "Odd \"Name",
            new RowUpdate([row["Key; 1"], row["at"]], [row["d"]], [new NewValue("Key; 1", "bad"), new NewValue("d", "x")]));

        Assert.Null(failure);
        Assert.Equal("bad x", await Scalar(session, "select concat_ws(' ', \"Key; 1\", d) from \"Odd \"\"Name\""));
    }

    // ---- what is written ----

    [Fact]
    public async Task Deletes_run_before_updates_and_inserts_whatever_their_order()
    {
        await using var session = await ItemsAsync();
        var one = await Item(session, 1);
        var two = await Item(session, 2);

        var failure = await Save(session, "items",
            new RowInsert([new NewValue("id", "2"), new NewValue("name", "new")]), // n gets its default
            new RowUpdate([one["id"]], [one["name"]], [new NewValue("name", "two"), new NewValue("n", null)]),
            new RowDelete([two["id"]]));

        Assert.Null(failure);
        Assert.Equal("1:two:- 2:new:7 3:three:-", await Items(session));
    }

    [Fact]
    public async Task Key_can_be_changed_and_a_row_of_defaults_inserted()
    {
        await using var session = await fixture.OpenSessionAsync();
        await Run(session,
            "drop table if exists counted",
            "create table counted (id int generated by default as identity primary key, note text default 'x')",
            "insert into counted values (10, 'a')");
        var row = await Load(session, "select * from counted");

        Assert.Null(await Save(session, "counted", new RowUpdate([row["id"]], [], [new NewValue("id", "20")]), new RowInsert([])));

        Assert.Equal("1x,20a", await Scalar(session, "select string_agg(id || note, ',' order by id) from counted"));
    }

    // ---- nothing is written ----

    [Theory]
    [InlineData("name", "toolong", "22001")] // not cut off to fit
    [InlineData("n", "abc", "22P02")]
    [InlineData("n", "100", "23514")]
    [InlineData("name", "two", "23505")]
    [InlineData("id", null, "23502")]
    public async Task Rejected_value_names_its_row_and_undoes_the_rest(string column, string? value, string sqlState)
    {
        await using var session = await ItemsAsync();
        string before = await Items(session);
        var (one, two, three) = (await Item(session, 1), await Item(session, 2), await Item(session, 3));

        var failure = await Save(session, "items",
            new RowUpdate([two["id"]], [two["n"]], [new NewValue("n", "50")]),
            new RowUpdate([one["id"]], [], [new NewValue(column, value)]),
            new RowDelete([three["id"]]));

        Assert.Equal(1, failure!.RowIndex);
        Assert.Equal(sqlState, failure.SqlState);
        Assert.NotEmpty(failure.Message);
        Assert.Equal(before, await Items(session)); // and the session is still usable
    }

    [Theory]
    [InlineData("update items set name = 'their' where id = 1", false)]
    [InlineData("update items set name = null where id = 1", false)]
    [InlineData("delete from items where id = 1", false)]
    [InlineData("update items set n = 55 where id = 1", true)] // a column that is not being edited
    public async Task Row_changed_by_someone_else_is_a_conflict_only_in_the_edited_cells(string theirs, bool saved)
    {
        await using var session = await ItemsAsync();
        await using var other = await fixture.OpenSessionAsync();
        var one = await Item(session, 1);
        var two = await Item(session, 2);
        await Run(other, theirs);
        string before = await Items(session);

        var failure = await Save(session, "items",
            new RowUpdate([two["id"]], [], [new NewValue("n", "50")]),
            new RowUpdate([one["id"]], [one["name"]], [new NewValue("name", "mine")]));

        if (saved)
        {
            Assert.Null(failure);
            Assert.StartsWith("1:mine:55 2:two:50", await Items(session));
            return;
        }
        Assert.Equal(1, failure!.RowIndex);
        Assert.Contains("no longer as it was loaded", failure.Message);
        Assert.Equal(before, await Items(session));
    }

    [Fact]
    public async Task Null_that_was_filled_in_and_a_row_already_deleted_are_conflicts()
    {
        await using var session = await ItemsAsync();
        var three = await Item(session, 3);
        await Run(session, "update items set n = 9 where id = 3");

        Assert.NotNull(await Save(session, "items", new RowUpdate([three["id"]], [three["n"]], [new NewValue("n", "1")])));

        await Run(session, "delete from items where id = 3");
        Assert.NotNull(await Save(session, "items", new RowDelete([three["id"]])));
    }

    [Fact]
    public async Task Constraint_checked_at_the_commit_is_reported_without_a_row()
    {
        await using var session = await fixture.OpenSessionAsync();
        await Run(session,
            "drop table if exists child, parent",
            "create table parent (id int primary key)",
            "create table child (id int primary key, parent int references parent deferrable initially deferred)");

        var failure = await Save(session, "child", new RowInsert([new NewValue("id", "1"), new NewValue("parent", "5")]));

        Assert.Null(failure!.RowIndex);
        Assert.Equal("23503", failure.SqlState);
        Assert.Equal(0L, await Scalar(session, "select count(*) from child"));
    }

    [Fact]
    public async Task Cancelling_a_save_that_waits_for_a_lock_writes_nothing_and_keeps_the_session()
    {
        await using var session = await ItemsAsync();
        await using var blocker = await fixture.OpenSessionAsync();
        var (one, two) = (await Item(session, 1), await Item(session, 2));
        string before = await Items(session);
        await Run(blocker, "begin", "update items set n = 3 where id = 2");
        using var cancel = new CancellationTokenSource();

        var saving = session.Writer.SaveAsync(new TableChanges("public", "items",
        [
            new RowUpdate([one["id"]], [], [new NewValue("n", "50")]),
            new RowUpdate([two["id"]], [], [new NewValue("n", "50")]),
        ]), cancel.Token);
        await Task.Delay(300);
        Assert.False(saving.IsCompleted);
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => saving.WaitAsync(TimeSpan.FromSeconds(10)));
        await Run(blocker, "rollback");
        Assert.Equal(before, await Items(session));
    }

    [Fact]
    public async Task Lost_connection_is_thrown_and_not_blamed_on_a_row()
    {
        await using var session = await ItemsAsync();
        await using var other = await fixture.OpenSessionAsync();
        var one = await Item(session, 1);
        await Run(other, $"select pg_terminate_backend({await Scalar(session, "select pg_backend_pid()")})");
        await Task.Delay(100);

        await Assert.ThrowsAnyAsync<Exception>(() => Save(session, "items", new RowDelete([one["id"]])));

        Assert.StartsWith("1:one:1", await Items(other));
    }

    // ---- columns ----

    [Fact]
    public async Task Columns_tell_what_only_the_server_can_set()
    {
        await using var session = await fixture.OpenSessionAsync();
        await Run(session,
            "drop table if exists described",
            """
            create table described (
                always int generated always as identity primary key,
                by_default int generated by default as identity,
                gone int,
                computed int generated always as (always * 2) stored,
                filled text not null default 'x',
                plain text)
            """,
            "alter table described drop column gone");

        var columns = await session.Metadata.GetColumnsAsync(new DbObjectNode(DbObjectKind.Table, "described", "public"));

        Assert.Equal(
            [
                new TableColumn("always", IsNullable: false, HasDefault: true, IsReadOnly: true),
                new TableColumn("by_default", IsNullable: false, HasDefault: true, IsReadOnly: false),
                new TableColumn("computed", IsNullable: true, HasDefault: true, IsReadOnly: true),
                new TableColumn("filled", IsNullable: false, HasDefault: true, IsReadOnly: false),
                new TableColumn("plain", IsNullable: true, HasDefault: false, IsReadOnly: false),
            ],
            columns);
    }
}
