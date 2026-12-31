using System.Diagnostics;
using BeharDB.Providers.Abstractions;
using Npgsql;

namespace BeharDB.Providers.PostgreSql.Tests;

[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Integration")]
public class PostgreSqlIntegrationTests(PostgreSqlFixture fixture)
{
    // ---- connect ----

    [Fact]
    public async Task Test_connection_reports_the_server_version()
    {
        var info = await fixture.Provider.TestConnectionAsync(fixture.Profile);

        Assert.Equal("PostgreSQL", info.ProductName);
        Assert.True(Version.Parse(info.Version).Major >= 13, info.Version);
    }

    [Fact]
    public async Task Wrong_password_fails_to_open_a_session()
    {
        var profile = fixture.Profile with { Password = "not-the-password" };

        var ex = await Assert.ThrowsAsync<PostgresException>(() => fixture.Provider.OpenSessionAsync(profile));

        Assert.Equal("28P01", ex.SqlState);
    }

    [Fact]
    public async Task Sessions_identify_themselves_as_BeharDB()
    {
        await using var session = await fixture.OpenSessionAsync();

        var events = await session.Queries.RunAsync("select current_setting('application_name')");

        Assert.Equal("BeharDB", Assert.IsType<RowBatch>(events[1]).Rows[0][0]);
    }

    // ---- query ----

    [Fact]
    public async Task Completion_functions_follow_visibility_and_include_overloads_without_procedures()
    {
        await using var session = await fixture.OpenSessionAsync();
        var catalog = Assert.IsAssignableFrom<ICompletionMetadata>(session.Metadata);
        foreach (string sql in new[]
        {
            "create schema fn_suggestions",
            "create function fn_suggestions.\"Get Total\"(i int) returns int language sql as 'select i'",
            "create function fn_suggestions.\"Get Total\"(s text) returns text language sql as 'select s'",
            "create procedure fn_suggestions.proc() language sql as 'select 1'"
        })
            Assert.IsType<StatementCompleted>((await session.Queries.RunAsync(sql))[^1]);

        var visible = await catalog.GetCompletionFunctionsAsync(null, default);
        Assert.DoesNotContain(visible, f => f.Schema == "fn_suggestions");
        Assert.Contains(visible, f => f.Name == "count" && f.HasArguments);
        Assert.Contains(visible, f => f.Name == "now" && !f.HasArguments);
        Assert.Contains(visible, f => f.Name == "row_number");
        Assert.Contains(visible, f => f.Name == "generate_series" && f.ReturnsSet);

        var specific = await catalog.GetCompletionFunctionsAsync("fn_suggestions", default);
        Assert.Equal(2, specific.Count);
        Assert.All(specific, f =>
        {
            Assert.Equal("Get Total", f.Name);
            Assert.True(f.RequiresQuotes);
        });
        Assert.Contains(specific, f => f.Signature == "Get Total(i integer) → integer");
        Assert.Empty(await catalog.GetCompletionFunctionsAsync("bad' schema", default));
    }

    [Fact]
    public async Task Completion_reads_committed_catalog_on_a_separate_connection_while_query_runs()
    {
        var profile = fixture.Profile with
        {
            Options = new Dictionary<string, string> { ["Search Path"] = "suggest_b,suggest_a,public" }
        };
        await using var session = await fixture.Provider.OpenSessionAsync(profile);
        var catalog = Assert.IsAssignableFrom<ICompletionMetadata>(session.Metadata);
        var queries = session.Queries;
        foreach (string sql in new[]
        {
            "create schema suggest_a", "create schema suggest_b",
            "create table suggest_a.orders (id int)",
            "create table suggest_b.orders (\"Order ID\" int)",
            "create view suggest_b.v as select * from suggest_b.orders",
            "create materialized view suggest_b.mv as select * from suggest_b.orders"
        })
        {
            Assert.IsType<StatementCompleted>((await queries.RunAsync(sql))[^1]);
        }

        var path = await catalog.GetSearchPathAsync(default);
        Assert.Equal(["suggest_b", "suggest_a"], path.Where(n => n.StartsWith("suggest_")));
        var schemas = await catalog.GetChildrenAsync(null);
        var ordersA = Assert.Single(await catalog.GetChildrenAsync(schemas.Single(s => s.Name == "suggest_a")));
        Assert.Equal(["id"], await catalog.GetCompletionColumnsAsync(ordersA, default));
        var running = queries.RunAsync("select pg_sleep(30)");
        await Task.Delay(200);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var relations = await catalog.GetChildrenAsync(schemas.Single(s => s.Name == "suggest_b"), timeout.Token);
            Assert.Contains(await catalog.GetCompletionFunctionsAsync("pg_catalog", timeout.Token), f => f.Name == "sum");
            Assert.Contains(relations, r => r.Kind == DbObjectKind.View);
            Assert.Contains(relations, r => r.Kind == DbObjectKind.MaterializedView);
            foreach (var relation in relations)
                Assert.Equal(["Order ID"], await catalog.GetCompletionColumnsAsync(relation, timeout.Token));
            Assert.False(running.IsCompleted);
        }
        finally
        {
            await queries.CancelAsync();
        }
        Assert.Equal("57014", Assert.IsType<QueryFailed>(Assert.Single(await running)).SqlState);
        await queries.RunAsync("alter table suggest_a.orders add column customer_id int");
        Assert.Equal(["id", "customer_id"], await catalog.GetCompletionColumnsAsync(ordersA, default));
    }

    [Fact]
    public async Task Select_streams_columns_then_rows_then_completion()
    {
        await using var session = await fixture.OpenSessionAsync();

        var events = await session.Queries.RunAsync("select 1 as id, 'a'::text as name, null::int as missing");

        Assert.Equal(3, events.Count);
        var columns = Assert.IsType<ResultSetStarted>(events[0]).Columns;
        Assert.Equal(["id", "name", "missing"], columns.Select(c => c.Name));
        Assert.Equal(["integer", "text", "integer"], columns.Select(c => c.DataTypeName));
        var row = Assert.Single(Assert.IsType<RowBatch>(events[1]).Rows);
        Assert.Equal([1, "a", null], row);
        Assert.IsType<StatementCompleted>(events[2]);
    }

    [Fact]
    public async Task Large_results_arrive_in_batches()
    {
        await using var session = await fixture.OpenSessionAsync();

        var events = await session.Queries.RunAsync(
            "select n from generate_series(1, 2500) n", new ExecuteOptions { BatchSize = 1000 });

        var batches = events.OfType<RowBatch>().ToList();
        Assert.Equal([1000, 1000, 500], batches.Select(b => b.Rows.Count));
        Assert.Equal(2500, batches[^1].Rows[^1][0]);
    }

    [Fact]
    public async Task Data_changes_report_rows_affected()
    {
        await using var session = await fixture.OpenSessionAsync();
        await session.Queries.RunAsync("create temp table t (id int)");

        var events = await session.Queries.RunAsync("insert into t values (1), (2), (3)");

        var completed = Assert.IsType<StatementCompleted>(Assert.Single(events));
        Assert.Equal(3, completed.RowsAffected);
    }

    [Fact]
    public async Task Syntax_error_is_reported_with_its_position_and_the_session_stays_usable()
    {
        await using var session = await fixture.OpenSessionAsync();

        var events = await session.Queries.RunAsync("select 1 frm x");

        var failure = Assert.IsType<QueryFailed>(Assert.Single(events));
        Assert.Equal("42601", failure.SqlState);
        Assert.Equal(14, failure.Position); // 1-based, at the "x"

        var after = await session.Queries.RunAsync("select 1");
        Assert.IsType<StatementCompleted>(after[^1]);
    }

    [Fact]
    public async Task Error_while_reading_rows_ends_the_stream_with_a_failure()
    {
        await using var session = await fixture.OpenSessionAsync();

        var events = await session.Queries.RunAsync("select 10 / (3 - n) from generate_series(1, 5) n");

        var failure = Assert.IsType<QueryFailed>(events[^1]);
        Assert.Equal("22012", failure.SqlState); // division by zero
        Assert.DoesNotContain(events, e => e is StatementCompleted);
    }

    [Fact]
    public async Task Cancel_stops_a_running_statement_on_the_server()
    {
        await using var session = await fixture.OpenSessionAsync();
        var stopwatch = Stopwatch.StartNew();

        var running = session.Queries.RunAsync("select pg_sleep(30)");
        await Task.Delay(500);
        await session.Queries.CancelAsync();
        var events = await running;

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"took {stopwatch.Elapsed}");
        var failure = Assert.IsType<QueryFailed>(events[^1]);
        Assert.Equal("57014", failure.SqlState); // query_canceled

        var after = await session.Queries.RunAsync("select 1");
        Assert.IsType<StatementCompleted>(after[^1]);
    }

    [Theory]
    [InlineData(true)] // the driver learns the types of the database when it connects
    [InlineData(false)]
    public async Task Values_without_a_dotnet_equivalent_do_not_lose_the_row(bool typeKnownWhenConnecting)
    {
        await using var creator = await fixture.OpenSessionAsync();
        await creator.Queries.RunAsync("drop type if exists pair");
        await creator.Queries.RunAsync("create type pair as (a int, b text)");
        await using var other = await fixture.OpenSessionAsync();
        var session = typeKnownWhenConnecting ? other : creator;

        var events = await session.Queries.RunAsync(
            "select 1 as before, 1e100::numeric as big, interval '1 month' as span, row(1, 'x')::pair as pair, 'after'::text as after");

        var row = Assert.Single(Assert.Single(events.OfType<RowBatch>()).Rows);
        Assert.Equal(1, row[0]);
        Assert.Equal("<unreadable numeric>", row[1]!.ToString());
        Assert.All(row[2..4], value => Assert.IsType<UnreadableValue>(value));
        Assert.Equal("after", row[4]);
        Assert.IsType<StatementCompleted>(events[^1]);
    }

    // ---- table pages ----

    [Fact]
    public async Task Primary_key_is_listed_in_key_order_and_empty_without_one()
    {
        await using var session = await fixture.OpenSessionAsync();
        await session.Queries.RunAsync("drop schema if exists \"Keys\" cascade");
        await session.Queries.RunAsync("create schema \"Keys\"");
        await session.Queries.RunAsync(
            "create table \"Keys\".\"Order Items\" (line int, note text, \"Order Id\" int, primary key (\"Order Id\", line) include (note))");
        await session.Queries.RunAsync("create table \"Keys\".log (id int unique)");
        await session.Queries.RunAsync("create view \"Keys\".v as select * from \"Keys\".log");

        Task<IReadOnlyList<string>> Key(DbObjectKind kind, string name) =>
            session.Metadata.GetPrimaryKeyAsync(new DbObjectNode(kind, name, "Keys"));

        Assert.Equal(["Order Id", "line"], await Key(DbObjectKind.Table, "Order Items"));
        Assert.Empty(await Key(DbObjectKind.Table, "log"));
        Assert.Empty(await Key(DbObjectKind.View, "v"));
    }

    [Fact]
    public async Task Foreign_keys_are_listed_with_what_they_refer_to()
    {
        await using var session = await fixture.OpenSessionAsync();
        foreach (string sql in new[]
        {
            "drop schema if exists \"Links\" cascade",
            "create schema \"Links\"",
            "create table \"Links\".\"Target\" (a int, \"B b\" int, primary key (a, \"B b\"))",
            "create table \"Links\".parted (id int primary key) partition by range (id)",
            "create table \"Links\".parted_1 partition of \"Links\".parted for values from (0) to (10)",
            "create table \"Links\".source (id int primary key, y int, x int, part int, parent int,"
                + " constraint k1 foreign key (x, y) references \"Links\".\"Target\" (a, \"B b\"),"
                + " constraint k2 foreign key (part) references \"Links\".parted,"
                + " constraint k3 foreign key (parent) references \"Links\".source) partition by hash (id)",
            "create table \"Links\".source_1 partition of \"Links\".source for values with (modulus 1, remainder 0)",
        })
        {
            Assert.IsType<StatementCompleted>((await session.Queries.RunAsync(sql))[^1]);
        }

        async Task<IEnumerable<string>> Keys(string table) =>
            (await session.Metadata.GetForeignKeysAsync(new DbObjectNode(DbObjectKind.Table, table, "Links")))
                .Select(k => $"{string.Join(",", k.Columns)} -> {k.Table.Schema}.{k.Table.Name}({string.Join(",", k.ReferencedColumns)})");

        string[] expected = ["x,y -> Links.Target(a,B b)", "part -> Links.parted(id)", "parent -> Links.source(id)"];
        Assert.Equal(expected, await Keys("source"));
        Assert.Equal(expected, await Keys("source_1"));
        Assert.Empty(await Keys("Target"));
    }

    [Fact]
    public async Task A_schema_is_read_whole_for_its_diagram()
    {
        await using var session = await fixture.OpenSessionAsync();
        foreach (string sql in new[]
        {
            "drop schema if exists \"Shop Map\" cascade",
            "drop schema if exists people cascade",
            "create schema \"Shop Map\"",
            "create schema people",
            "create table people.person (id int primary key)",
            "create table \"Shop Map\".\"Order\" (id bigint generated always as identity primary key, buyer int not null references people.person,"
                + " note varchar(20))",
            "create table \"Shop Map\".line (\"order\" bigint, n int, primary key (\"order\", n),"
                + " constraint line_order foreign key (\"order\") references \"Shop Map\".\"Order\")",
            "create table \"Shop Map\".parted (id int primary key, \"order\" bigint references \"Shop Map\".\"Order\") partition by range (id)",
            "create table \"Shop Map\".parted_1 partition of \"Shop Map\".parted for values from (0) to (10)",
            "create table \"Shop Map\".empty ()",
            "create view \"Shop Map\".v as select 1 as one",
        })
        {
            Assert.IsType<StatementCompleted>((await session.Queries.RunAsync(sql))[^1]);
        }

        var diagram = await Assert.IsAssignableFrom<IDiagramMetadata>(session.Metadata).GetSchemaDiagramAsync("Shop Map");

        // Tables only, a partitioned one once, and one without columns too.
        Assert.Equal(["Order", "empty", "line", "parted"], diagram.Tables.Select(t => t.Name));
        Assert.Equal(
            ["id bigint PK", "buyer integer", "note character varying(20) null"],
            diagram.Tables[0].Columns.Select(c => $"{c.Name} {c.Type}{(c.IsPrimaryKey ? " PK" : "")}{(c.IsNullable ? " null" : "")}"));
        Assert.Empty(diagram.Tables[1].Columns);
        Assert.Equal(["order", "n"], diagram.Tables[2].Columns.Where(c => c.IsPrimaryKey).Select(c => c.Name));
        Assert.Equal(
            ["Order(buyer) -> people.person(id)", "line(order) -> Shop Map.Order(id)", "parted(order) -> Shop Map.Order(id)"],
            diagram.References.Select(r => $"{r.Table}({string.Join(",", r.Columns)}) -> {r.TargetSchema}.{r.TargetTable}({string.Join(",", r.TargetColumns)})"));
        Assert.Equal("line_order", diagram.References[1].Name);
    }

    [Theory]
    [InlineData("it's; --")]
    [InlineData(@"c:\'x\")]
    [InlineData("two\nlines")]
    [InlineData("")]
    public async Task Filter_built_from_a_value_finds_exactly_its_row(string value)
    {
        await using var session = await fixture.OpenSessionAsync();
        var dialect = fixture.Provider.Dialect;
        string filter = dialect.BuildFilter([("Key", value), ("n", "1")]);
        var request = new TablePageRequest(null, "ignored")
        {
            Query = "select v as \"Key\", 1::bigint as n from (values ('it''s; --'), (E'c:\\\\''x\\\\'), (E'two\\nlines'), ('')) t(v)",
            Filter = filter,
            Limit = 10,
        };

        foreach (string setting in new[] { "on", "off" })
        {
            await session.Queries.RunAsync($"set standard_conforming_strings = {setting}");
            if (setting == "off" && (await session.Queries.RunAsync("show standard_conforming_strings")).OfType<RowBatch>().Single().Rows[0][0] is "on")
            {
                continue; // newer servers no longer turn it off
            }
            var events = await session.Queries.RunAsync(dialect.BuildPageQuery(request).Text, new ExecuteOptions { SingleStatement = true });
            Assert.Equal(value, Assert.Single(events.OfType<RowBatch>().SelectMany(b => b.Rows))[0]);
        }
    }

    [Theory]
    [InlineData("n > 7 or n = 1", new[] { 1, 8, 9, 10 })]
    [InlineData("n > 8 -- a comment", new[] { 9, 10 })]
    [InlineData("name = 'a;b'", new[] { 2 })]
    [InlineData(@"name = E'\'; x'", new[] { 3 })]
    [InlineData("n > 100", new int[0])]
    public async Task Filter_selects_rows(string filter, int[] expected)
    {
        await using var session = await FilterTableAsync();

        var events = await RunFilterAsync(session, filter);

        Assert.IsType<StatementCompleted>(events[^1]);
        Assert.Equal(expected, events.OfType<RowBatch>().SelectMany(b => b.Rows).Select(r => (int)r[0]!));
    }

    [Theory]
    [InlineData("true); delete from filter_rows; --")]
    [InlineData("true); delete from filter_rows where (true")]
    [InlineData(@"name = E'\''); delete from filter_rows; --'")] // our own splitter takes this for one statement
    [InlineData("n >")]
    [InlineData("no_such_column = 1")]
    public async Task Bad_filter_fails_changes_nothing_and_keeps_the_session(string filter)
    {
        await using var session = await FilterTableAsync();

        var events = await RunFilterAsync(session, filter);

        Assert.IsType<QueryFailed>(Assert.Single(events));
        var count = await session.Queries.RunAsync("select count(*) from filter_rows");
        Assert.Equal(10L, Assert.Single(count.OfType<RowBatch>()).Rows[0][0]);
    }

    [Fact]
    public async Task Single_statement_can_be_cancelled_on_the_server()
    {
        await using var session = await fixture.OpenSessionAsync();

        var running = session.Queries.RunAsync("select pg_sleep(30)", new ExecuteOptions { SingleStatement = true });
        await Task.Delay(500);
        await session.Queries.CancelAsync();
        var events = await running.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("57014", Assert.IsType<QueryFailed>(events[^1]).SqlState);
    }

    // ---- typed SQL, which runs read-only ----

    private static readonly ExecuteOptions ReadOnly = new() { ReadOnly = true };

    private string PageOf(string query, params SortColumn[] orderBy) =>
        fixture.Provider.Dialect.BuildPageQuery(
            new TablePageRequest("public", "filter_rows") { Query = query, OrderBy = orderBy, Limit = 100 }).Text;

    private static async Task<object?> CountAsync(IDbSession session) =>
        Assert.Single((await session.Queries.RunAsync("select count(*) from filter_rows")).OfType<RowBatch>()).Rows[0][0];

    [Fact]
    public async Task Typed_query_is_paged_in_its_own_order_or_the_one_asked_for()
    {
        await using var session = await FilterTableAsync();
        const string query = "with big as (select n from filter_rows where n > 7) select n, n * 2 as twice from big order by n desc -- note";

        var own = await session.Queries.RunAsync(PageOf(query), ReadOnly);
        var asked = await session.Queries.RunAsync(PageOf(query, new SortColumn("twice")), ReadOnly);

        Assert.Equal(["n", "twice"], Assert.IsType<ResultSetStarted>(own[0]).Columns.Select(c => c.Name));
        Assert.Equal([10, 9, 8], own.OfType<RowBatch>().Single().Rows.Select(r => r[0]));
        Assert.Equal([8, 9, 10], asked.OfType<RowBatch>().Single().Rows.Select(r => r[0]));
        Assert.IsType<StatementCompleted>(own[^1]);
    }

    [Theory]
    [InlineData("delete from filter_rows")]
    [InlineData("delete from filter_rows returning n")]
    [InlineData("with gone as (delete from filter_rows returning n) select n from gone")]
    [InlineData("select set_config('transaction_read_only', 'off', false)")]
    [InlineData("select clear_filter_rows()")]
    [InlineData("select set_config('transaction_read_only', 'off', true), clear_filter_rows()")]
    [InlineData("select 1) as query; delete from filter_rows; select * from (select 1")]
    public async Task Read_only_statement_cannot_change_data(string sql)
    {
        await using var session = await FilterTableAsync();
        await session.Queries.RunAsync(
            "create or replace function clear_filter_rows() returns int as $$ begin delete from filter_rows; return 1; end $$ language plpgsql");

        // Both ways, because it is the transaction that must hold, whatever the statement is wrapped in.
        foreach (string text in new[] { PageOf(sql), sql })
        {
            Assert.IsType<QueryFailed>((await session.Queries.RunAsync(text, ReadOnly))[^1]);
            Assert.Equal(10L, await CountAsync(session));
        }
    }

    [Fact]
    public async Task Session_can_write_again_after_a_read_only_statement_succeeded_failed_or_was_left_early()
    {
        await using var session = await FilterTableAsync();

        await session.Queries.RunAsync("select n from filter_rows", ReadOnly);
        await session.Queries.RunAsync("select nope from filter_rows", ReadOnly);
        await foreach (var _ in session.Queries.ExecuteAsync(new SqlStatement("select n from filter_rows"), ReadOnly))
        {
            break;
        }

        Assert.IsType<StatementCompleted>((await session.Queries.RunAsync("delete from filter_rows where n = 1"))[^1]);
        Assert.Equal(9L, await CountAsync(session));
    }

    [Fact]
    public async Task Read_only_statement_can_be_cancelled_and_the_session_stays_usable()
    {
        await using var session = await FilterTableAsync();

        var running = session.Queries.RunAsync(PageOf("select pg_sleep(30)"), ReadOnly);
        await Task.Delay(500);
        await session.Queries.CancelAsync();
        var events = await running.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("57014", Assert.IsType<QueryFailed>(events[^1]).SqlState);
        Assert.Equal(10L, await CountAsync(session));
    }

    private async Task<IDbSession> FilterTableAsync()
    {
        var session = await fixture.OpenSessionAsync();
        await session.Queries.RunAsync("drop table if exists filter_rows");
        await session.Queries.RunAsync("create table filter_rows (n int primary key, name text)");
        await session.Queries.RunAsync(
            "insert into filter_rows select i, case i when 2 then 'a;b' when 3 then chr(39) || '; x' else 'x' end from generate_series(1, 10) i");
        return session;
    }

    private Task<List<QueryEvent>> RunFilterAsync(IDbSession session, string filter) =>
        session.Queries.RunAsync(
            fixture.Provider.Dialect.BuildPageQuery(new TablePageRequest("public", "filter_rows")
            {
                Filter = filter,
                OrderBy = [new SortColumn("n")],
                Limit = 100,
            }).Text,
            new ExecuteOptions { SingleStatement = true });

    [Fact]
    public async Task Reading_the_key_and_a_page_uses_one_connection()
    {
        const string name = "one-connection-test";
        var profile = fixture.Profile with { Options = new Dictionary<string, string> { ["Application Name"] = name } };
        await using var session = await fixture.Provider.OpenSessionAsync(profile);

        await session.Metadata.GetPrimaryKeyAsync(new DbObjectNode(DbObjectKind.Table, "pg_class", "pg_catalog"));
        await session.Queries.RunAsync("select * from pg_catalog.pg_class limit 1");

        var events = await session.Queries.RunAsync($"select count(*) from pg_stat_activity where application_name = '{name}'");
        Assert.Equal(1L, Assert.Single(events.OfType<RowBatch>()).Rows[0][0]);
    }

    [Fact]
    public async Task Cancelling_the_key_read_leaves_the_session_usable()
    {
        var orders = new DbObjectNode(DbObjectKind.Table, "pg_class", "pg_catalog");
        await using var session = await fixture.OpenSessionAsync();
        await using var blocker = await fixture.OpenSessionAsync();
        await blocker.Queries.RunAsync("begin");
        await blocker.Queries.RunAsync("lock table pg_catalog.pg_index in access exclusive mode");
        try
        {
            using var cancel = new CancellationTokenSource();
            var reading = session.Metadata.GetPrimaryKeyAsync(orders, cancel.Token);
            await Task.Delay(300);
            Assert.False(reading.IsCompleted); // waits for the lock

            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            await blocker.Queries.RunAsync("rollback");
        }

        Assert.Equal(["oid"], await session.Metadata.GetPrimaryKeyAsync(orders));
    }

    [Fact]
    public async Task Pages_cover_every_row_once_even_when_rows_were_updated()
    {
        await using var session = await fixture.OpenSessionAsync();
        await session.Queries.RunAsync("drop table if exists \"Paged Rows\"");
        await session.Queries.RunAsync("create table \"Paged Rows\" (id int primary key, n int)");
        await session.Queries.RunAsync("insert into \"Paged Rows\" select i, 0 from generate_series(1, 25) i");
        var ids = new List<object?>();

        for (int offset = 0; offset < 30; offset += 10)
        {
            var query = fixture.Provider.Dialect.BuildPageQuery(
                new TablePageRequest("public", "Paged Rows") { OrderBy = [new SortColumn("id")], Limit = 10, Offset = offset });
            var events = await session.Queries.RunAsync(query.Text);
            ids.AddRange(events.OfType<RowBatch>().SelectMany(b => b.Rows).Select(r => r[0]));
            // An update moves rows physically, which would reorder an unordered read.
            await session.Queries.RunAsync("update \"Paged Rows\" set n = n + 1 where id <= 5");
        }

        Assert.Equal(Enumerable.Range(1, 25).Cast<object?>(), ids);
    }

    [Fact]
    public async Task Sorted_pages_with_many_equal_values_cover_every_row_once()
    {
        await using var session = await fixture.OpenSessionAsync();
        await session.Queries.RunAsync("drop table if exists sorted_rows");
        await session.Queries.RunAsync("create table sorted_rows (id int primary key, \"Group\" int)");
        await session.Queries.RunAsync("insert into sorted_rows select i, i % 2 from generate_series(1, 20) i");
        var ids = new List<object?>();

        for (int offset = 0; offset < 20; offset += 5)
        {
            var query = fixture.Provider.Dialect.BuildPageQuery(new TablePageRequest("public", "sorted_rows")
            {
                OrderBy = [new SortColumn("Group", Descending: true), new SortColumn("id")],
                Limit = 5,
                Offset = offset,
            });
            var events = await session.Queries.RunAsync(query.Text);
            ids.AddRange(events.OfType<RowBatch>().SelectMany(b => b.Rows).Select(r => r[0]));
        }

        var odd = Enumerable.Range(1, 20).Where(i => i % 2 == 1);
        var even = Enumerable.Range(1, 20).Where(i => i % 2 == 0);
        Assert.Equal(odd.Concat(even).Cast<object?>(), ids);
    }

    // ---- metadata ----

    [Fact]
    public async Task Metadata_lists_schemas_then_their_tables_and_views()
    {
        await using var session = await fixture.OpenSessionAsync();
        await session.Queries.RunAsync("drop schema if exists shop cascade");
        await session.Queries.RunAsync("create schema shop");
        await session.Queries.RunAsync("create table shop.orders (id int primary key, total numeric)");
        await session.Queries.RunAsync("create view shop.big_orders as select * from shop.orders where total > 100");
        await session.Queries.RunAsync("create materialized view shop.order_totals as select sum(total) from shop.orders");

        var schemas = await session.Metadata.GetChildrenAsync(null);
        var shop = Assert.Single(schemas, s => s.Name == "shop");
        Assert.Equal(DbObjectKind.Schema, shop.Kind);
        Assert.Contains(schemas, s => s.Name == "public");
        Assert.DoesNotContain(schemas, s => s.Name.StartsWith("pg_toast"));

        var children = await session.Metadata.GetChildrenAsync(shop);
        Assert.Equal(
            [("big_orders", DbObjectKind.View), ("order_totals", DbObjectKind.MaterializedView), ("orders", DbObjectKind.Table)],
            children.Select(c => (c.Name, c.Kind)));
        Assert.All(children, c => Assert.Equal("shop", c.Schema));
    }

    [Fact]
    public async Task Metadata_can_be_read_while_a_query_runs_on_the_session()
    {
        await using var session = await fixture.OpenSessionAsync();

        var running = session.Queries.RunAsync("select pg_sleep(2)");
        var schemas = await session.Metadata.GetChildrenAsync(null);

        Assert.False(running.IsCompleted);
        Assert.NotEmpty(schemas);
        await running;
    }
}

[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Integration")]
public class PostgreSqlBackupIntegrationTests(PostgreSqlFixture fixture)
{
    [Theory]
    [InlineData(BackupFormat.PlainSql)]
    [InlineData(BackupFormat.Archive)]
    public async Task Backup_restores_into_a_new_database(BackupFormat format)
    {
        // Needs pg_dump on this machine, as new as the test server; otherwise there is nothing to test.
        var provider = fixture.Provider;
        var info = await provider.TestConnectionAsync(fixture.Profile);
        var tools = PostgreSqlBackup.FindTools(null);
        if (tools.Count == 0 || tools[0].Major < Version.Parse(info.Version).Major)
        {
            return;
        }

        string table = $"backup_{format}".ToLowerInvariant();
        string target = $"restored_{format}".ToLowerInvariant();
        await using (var session = await fixture.OpenSessionAsync())
        {
            await session.Queries.RunAsync($"drop table if exists {table}; create table {table} (id int primary key, name text)");
            await session.Queries.RunAsync($"insert into {table} values (1, 'one'), (2, 'two')");
            await session.Queries.RunAsync($"drop database if exists {target}");
            await session.Queries.RunAsync($"create database {target}");
        }

        string file = Path.Combine(Path.GetTempPath(), $"behardb-{Guid.NewGuid():N}{provider.FileExtension(format)}");
        try
        {
            var lines = new List<string>();
            await provider.BackupAsync(fixture.Profile, new BackupRequest(file, format) { SkipOwnership = true }, new SyncProgress(lines));
            Assert.True(new FileInfo(file).Length > 0);
            Assert.False(File.Exists(file + ".partial"));
            Assert.NotEmpty(lines);

            var result = await provider.RestoreAsync(fixture.Profile, new RestoreRequest(file, target) { SkipOwnership = true });
            Assert.True(result.ErrorCount == 0, result.FirstError);

            await using var restored = await provider.OpenSessionAsync(fixture.Profile with { Database = target });
            var events = await restored.Queries.RunAsync($"select count(*) from {table}");
            Assert.Equal(2L, Assert.IsType<RowBatch>(events[1]).Rows[0][0]);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task Failed_backup_leaves_no_file()
    {
        if (PostgreSqlBackup.FindTools(null).Count == 0)
        {
            return;
        }
        var info = await fixture.Provider.TestConnectionAsync(fixture.Profile);
        if (PostgreSqlBackup.FindTools(null)[0].Major < Version.Parse(info.Version).Major)
        {
            return;
        }
        // pg_dump connects, then cannot open its output file.
        string file = Path.Combine(Path.GetTempPath(), $"behardb-{Guid.NewGuid():N}", "missing-folder.sql");

        var ex = await Assert.ThrowsAsync<BackupException>(() => fixture.Provider.BackupAsync(
            fixture.Profile, new BackupRequest(file, BackupFormat.PlainSql)));

        Assert.Contains("pg_dump", ex.Message);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task Databases_are_created_listed_and_deleted_even_while_in_use()
    {
        var provider = fixture.Provider;
        string name = "Delete me";
        await using (var session = await fixture.OpenSessionAsync())
        {
            await session.Queries.RunAsync("drop database if exists \"Delete me\" with (force)");
        }
        await provider.CreateDatabaseAsync(fixture.Profile, name);
        Assert.Contains(name, await provider.ListDatabasesAsync(fixture.Profile));
        var exists = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.CreateDatabaseAsync(fixture.Profile, name));
        Assert.Contains("already exists", exists.Message);

        await using var user = await provider.OpenSessionAsync(fixture.Profile with { Database = name });
        await provider.DropDatabaseAsync(fixture.Profile, name);

        var after = await provider.ListDatabasesAsync(fixture.Profile);
        Assert.DoesNotContain(name, after);
        Assert.Contains(fixture.Profile.Database, after);
        // With the connection's own database gone, the others are still listed.
        Assert.Contains("postgres", await provider.ListDatabasesAsync(fixture.Profile with { Database = name }));
    }

    [Fact]
    public async Task Restore_creates_a_missing_database_and_can_replace_one()
    {
        var provider = fixture.Provider;
        var info = await provider.TestConnectionAsync(fixture.Profile);
        var tools = PostgreSqlBackup.FindTools(null);
        if (tools.Count == 0 || tools[0].Major < Version.Parse(info.Version).Major)
        {
            return;
        }

        const string target = "replaced";
        await using (var session = await fixture.OpenSessionAsync())
        {
            await session.Queries.RunAsync("drop table if exists kept; create table kept (id int); insert into kept values (1)");
            await session.Queries.RunAsync($"drop database if exists {target} with (force)");
        }

        string file = Path.Combine(Path.GetTempPath(), $"behardb-{Guid.NewGuid():N}.backup");
        try
        {
            await provider.BackupAsync(fixture.Profile, new BackupRequest(file, BackupFormat.Archive) { SkipOwnership = true });

            // Into a database that does not exist: it is created.
            var first = await provider.RestoreAsync(fixture.Profile, new RestoreRequest(file, target) { SkipOwnership = true });
            Assert.True(first.ErrorCount == 0, first.FirstError);

            // Something added afterwards goes when the database is replaced, even with someone connected.
            await using (var other = await provider.OpenSessionAsync(fixture.Profile with { Database = target }))
            {
                await other.Queries.RunAsync("create table added (id int)");
                var lines = new List<string>();
                var second = await provider.RestoreAsync(
                    fixture.Profile, new RestoreRequest(file, target) { SkipOwnership = true, ReplaceDatabase = true }, new SyncProgress(lines));
                Assert.True(second.ErrorCount == 0, second.FirstError);
                Assert.Contains($"Deleting the database {target}…", lines);
            }

            await using var restored = await provider.OpenSessionAsync(fixture.Profile with { Database = target });
            var events = await restored.Queries.RunAsync(
                "select count(*) from information_schema.tables where table_name in ('kept', 'added')");
            Assert.Equal(1L, Assert.IsType<RowBatch>(events[1]).Rows[0][0]);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData(BackupFormat.PlainSql)]
    [InlineData(BackupFormat.Archive)]
    public async Task Backup_of_chosen_schemas_restores_into_a_new_database_without_errors(BackupFormat format)
    {
        // A backup of chosen schemas, as DBeaver makes with pg_dump --schema, holds CREATE SCHEMA public,
        // which a new database, with a public schema of its own, would refuse.
        var provider = fixture.Provider;
        var info = await provider.TestConnectionAsync(fixture.Profile);
        var tools = PostgreSqlBackup.FindTools(null);
        if (tools.Count == 0 || tools[0].Major < Version.Parse(info.Version).Major)
        {
            return;
        }

        string source = $"own_public_{format}".ToLowerInvariant();
        string target = $"own_public_{format}_restored".ToLowerInvariant();
        await using (var session = await fixture.OpenSessionAsync())
        {
            await session.Queries.RunAsync($"drop database if exists {source} with (force)");
            await session.Queries.RunAsync($"drop database if exists {target} with (force)");
            await session.Queries.RunAsync($"create database {source}");
        }
        var sourceProfile = fixture.Profile with { Database = source };
        await using (var session = await provider.OpenSessionAsync(sourceProfile))
        {
            await session.Queries.RunAsync("create schema app; create table app.orders (id int primary key); insert into app.orders values (1)");
            await session.Queries.RunAsync("create table public.items (id int primary key); insert into public.items values (1), (2)");
        }

        string file = Path.Combine(Path.GetTempPath(), $"behardb-{Guid.NewGuid():N}{provider.FileExtension(format)}");
        try
        {
            var dump = new System.Diagnostics.ProcessStartInfo(tools[0].Executable("pg_dump")) { RedirectStandardError = true };
            foreach (var arg in new[] { "--format", format == BackupFormat.Archive ? "custom" : "plain", "--schema", "app", "--schema", "public", "--file", file }
                         .Concat(PostgreSqlBackup.ConnectionArgs(sourceProfile, source)))
            {
                dump.ArgumentList.Add(arg);
            }
            foreach (var (key, value) in PostgreSqlBackup.ToolEnvironment(sourceProfile))
            {
                dump.Environment[key] = value;
            }
            using (var process = System.Diagnostics.Process.Start(dump)!)
            {
                string stderr = await process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync();
                Assert.True(process.ExitCode == 0, stderr);
            }
            if (format == BackupFormat.PlainSql)
            {
                Assert.Contains("CREATE SCHEMA public;", File.ReadAllLines(file));
            }

            // Into a database that does not exist yet, and again replacing it.
            foreach (bool replace in new[] { false, true })
            {
                var result = await provider.RestoreAsync(
                    fixture.Profile, new RestoreRequest(file, target) { SkipOwnership = true, ReplaceDatabase = replace });
                Assert.True(result.ErrorCount == 0, result.FirstError);
            }

            await using var restored = await provider.OpenSessionAsync(fixture.Profile with { Database = target });
            var events = await restored.Queries.RunAsync("select count(*) from public.items");
            Assert.Equal(2L, Assert.IsType<RowBatch>(events[1]).Rows[0][0]);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task A_user_backs_up_the_schemas_they_may_use_when_another_is_closed_to_them()
    {
        // A schema the user may not use makes a backup of the whole database fail with "permission denied".
        var provider = fixture.Provider;
        var info = await provider.TestConnectionAsync(fixture.Profile);
        var tools = PostgreSqlBackup.FindTools(null);
        if (tools.Count == 0 || tools[0].Major < Version.Parse(info.Version).Major)
        {
            return;
        }

        const string database = "closed_schema";
        await using (var session = await fixture.OpenSessionAsync())
        {
            await session.Queries.RunAsync($"drop database if exists {database} with (force)");
            await session.Queries.RunAsync("drop role if exists limited_reader");
            await session.Queries.RunAsync("create role limited_reader login password 'reader-pw'");
            await session.Queries.RunAsync($"create database {database}");
        }
        await using (var session = await provider.OpenSessionAsync(fixture.Profile with { Database = database }))
        {
            await session.Queries.RunAsync("""
                create schema "Sales*"; create table "Sales*".orders (id int); insert into "Sales*".orders values (7);
                create schema closed; create table closed.secrets (id int);
                create table public.items (id int);
                grant usage on schema "Sales*" to limited_reader;
                grant select on all tables in schema "Sales*", public to limited_reader;
                """);
        }

        var reader = fixture.Profile with { Database = database, Username = "limited_reader", Password = "reader-pw" };
        var schemas = await provider.ListSchemasAsync(reader);
        Assert.Equal([new("Sales*", true), new("closed", false), new("public", true)], schemas);

        string file = Path.Combine(Path.GetTempPath(), $"behardb-{Guid.NewGuid():N}.sql");
        try
        {
            var whole = await Assert.ThrowsAsync<BackupException>(() =>
                provider.BackupAsync(reader, new BackupRequest(file, BackupFormat.PlainSql) { SkipOwnership = true }));
            Assert.Contains("permission denied", whole.Message);

            var request = new BackupRequest(file, BackupFormat.PlainSql)
            {
                SkipOwnership = true,
                Schemas = schemas.Where(s => s.CanRead).Select(s => s.Name).ToList(),
            };
            await provider.BackupAsync(reader, request);
            string script = File.ReadAllText(file);
            Assert.Contains("\"Sales*\".orders", script);
            Assert.Contains("public.items", script);
            Assert.DoesNotContain("secrets", script);
        }
        finally
        {
            File.Delete(file);
        }
    }

    private sealed class SyncProgress(List<string> lines) : IProgress<string>
    {
        public void Report(string value)
        {
            lock (lines)
            {
                lines.Add(value);
            }
        }
    }
}
