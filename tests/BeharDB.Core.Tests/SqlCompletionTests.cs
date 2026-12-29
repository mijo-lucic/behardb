using BeharDB.Providers.Abstractions;
using BeharDB.Providers.ContractTests;
using BeharDB.Providers.PostgreSql;

namespace BeharDB.Core.Tests;

public sealed class SqlCompletionTests : IAsyncLifetime
{
    private readonly FakeDatabaseProvider _provider = new() { SearchPath = ["sales", "public"] };
    private IDbSession _session = null!;
    private SqlCompletionService _service = null!;

    public async Task InitializeAsync()
    {
        _provider.Tree[""] = [new(DbObjectKind.Schema, "public"), new(DbObjectKind.Schema, "sales"), new(DbObjectKind.Schema, "Odd.Schema")];
        _provider.Tree["public"] = [new(DbObjectKind.View, "orders", "public")];
        _provider.Tree["sales"] = [new(DbObjectKind.Table, "orders", "sales"), new(DbObjectKind.Table, "customers", "sales")];
        _provider.Tree["Odd.Schema"] = [new(DbObjectKind.MaterializedView, "The \"View\"", "Odd.Schema")];
        _provider.CompletionColumns[("sales", "orders")] = ["id", "customer_id"];
        _provider.CompletionColumns[("sales", "customers")] = ["id", "name"];
        _provider.CompletionColumns[("public", "orders")] = ["view_id"];
        _provider.CompletionColumns[("Odd.Schema", "The \"View\"")] = ["Odd Name", "odd name"];
        _session = await _provider.OpenSessionAsync(new ConnectionProfile { ProviderId = "fake", Name = "dev" });
        _service = new(new PostgreSqlDialect(), (ICompletionMetadata)_session.Metadata);
    }

    public async Task DisposeAsync()
    {
        _service.Dispose();
        await _session.DisposeAsync();
    }

    private Task<CompletionResult?> Complete(string sql, CancellationToken ct = default, bool automatic = false) =>
        _service.CompleteAsync(sql.Replace("|", ""), sql.IndexOf('|'), automatic, ct);

    private static IEnumerable<CompletionItem> Columns(CompletionResult result) =>
        result.Items.Where(item => item.Kind == "Column");

    [Theory]
    [InlineData("|", "SELECT")]
    [InlineData("select 1; |", "SELECT")]
    [InlineData("-- heading\nsel|", "select")]
    [InlineData("INS|", "INSERT INTO")]
    [InlineData("create ta|", "table")]
    [InlineData("create or|", "or replace")]
    [InlineData("select rank() over (pa|) from orders", "partition by")]
    [InlineData("SELECT * FR|", "FROM")]
    [InlineData("select * from orders wh|", "where")]
    [InlineData("select * from orders left jo|", "join")]
    [InlineData("select * from orders gr|", "group by")]
    [InlineData("select * from orders ORD| BY id", "ORDER")]
    [InlineData("select * from orders order b|", "by")]
    [InlineData("select * from orders order by id de|", "desc")]
    [InlineData("select * from orders where id is no|", "not null")]
    [InlineData("select * from orders where exists (sel|)", "select")]
    [InlineData("with x as (sel|) select * from x", "select")]
    [InlineData("with x as (select 1) SEL|", "SELECT")]
    public async Task Keywords_follow_the_clause_and_prefix_case_without_a_connection(string sql, string expected)
    {
        using var offline = new SqlCompletionService(new PostgreSqlDialect(), null);
        var result = await offline.CompleteAsync(sql.Replace("|", ""), sql.IndexOf('|'), false, default);
        Assert.Contains(result!.Items, i => i.Kind == "Keyword" && i.InsertText == expected);
    }

    [Theory]
    [InlineData("select cou|", "count()", 1)]
    [InlineData("select no|", "now()", 0)]
    [InlineData("select COUNT|(*)", "count", 0)]
    [InlineData("select coale| (id, 0)", "coalesce", 0)]
    [InlineData("select row_nu|", "row_number()", 0)]
    [InlineData("select pg_catalog.date_tr|", "date_trunc()", 1)]
    [InlineData("select * from generate_s|", "generate_series()", 1)]
    [InlineData("with q as (select jsonb_bu|) select * from q", "jsonb_build_object()", 1)]
    [InlineData("select * from orders where lo|", "lower()", 1)]
    [InlineData("select * from orders having su|", "sum()", 1)]
    [InlineData("select coalesce(le|, 0)", "length()", 1)]
    public async Task Offline_functions_handle_parentheses_and_caret(string sql, string insert, int caretBack)
    {
        using var offline = new SqlCompletionService(new PostgreSqlDialect(), null);
        var result = await offline.CompleteAsync(sql.Replace("|", ""), sql.IndexOf('|'), true, default);
        Assert.Contains(result!.Items, i => i.Kind == "Function" && i.InsertText == insert && i.CaretBack == caretBack);
    }

    [Fact]
    public async Task Live_builtins_replace_offline_names_and_keep_special_sql_forms()
    {
        _provider.SearchPath = ["pg_catalog", "sales"];
        _provider.Functions.AddRange([
            new("count", "pg_catalog", "count() → bigint", HasArguments: false),
            new("count", "pg_catalog", "count(any) → bigint"),
            new("now", "pg_catalog", "now() → timestamp with time zone", HasArguments: false)
        ]);
        var result = (await Complete("select |"))!;
        var count = Assert.Single(result.Items, i => i.Name == "count");
        Assert.Equal(("count()", 1), (count.InsertText, count.CaretBack));
        Assert.Equal(0, Assert.Single(result.Items, i => i.Name == "now").CaretBack);
        Assert.Contains(result.Items, i => i.InsertText == "coalesce()");
        Assert.DoesNotContain(result.Items, i => i.Name == "random_normal");
    }

    [Fact]
    public async Task Functions_are_cached_grouped_by_overload_and_match_schema_qualification()
    {
        _provider.Functions.AddRange([
            new("Get Total", "sales", "Get Total(integer) → integer", RequiresQuotes: true),
            new("Get Total", "sales", "Get Total(text) → integer", RequiresQuotes: true),
            new("get_other", "private"),
            new("get_rows", "sales", ReturnsSet: true)
        ]);
        var result = await Complete("select get|");
        var total = Assert.Single(result!.Items, i => i.Name == "Get Total");
        Assert.Equal("\"sales\".\"Get Total\"()", total.InsertText);
        Assert.Contains("integer)", total.Description);
        Assert.Contains("text)", total.Description);
        Assert.DoesNotContain(result.Items, i => i.Name == "get_other");
        await Complete("select get_|");
        Assert.Equal(1, _provider.FunctionReads);
        var qualified = await Complete("select sales.\"Ge|\"");
        Assert.Equal("\"Get Total\"()", Assert.Single(qualified!.Items).InsertText);
        Assert.Equal("get_other()", Assert.Single((await Complete("select private.get|"))!.Items).InsertText);
        Assert.Equal("\"sales\".get_rows()", Assert.Single((await Complete("select * from get|"))!.Items).InsertText);
        Assert.Equal(3, _provider.FunctionReads);
    }

    [Fact]
    public async Task Alias_dots_and_non_expression_positions_keep_functions_and_keywords_out()
    {
        _provider.Functions.Add(new("id_fn", "sales"));
        var alias = await Complete("select sales.| from orders sales");
        Assert.All(alias!.Items, i => Assert.Equal("Column", i.Kind));
        Assert.Equal(0, _provider.FunctionReads);
        foreach (var sql in new[] { "select \"cou|\"", "update cou|", "insert into cou|", "select * from cou|", "select 1 as cou|" })
            Assert.DoesNotContain((await Complete(sql))?.Items ?? [], i => i.Kind is "Keyword" or "Function");
    }

    [Fact]
    public async Task Statement_start_and_comments_do_not_read_the_catalog()
    {
        Assert.Equal("select", Assert.Single((await Complete("sel|", automatic: true))!.Items).InsertText);
        foreach (var sql in new[] { "-- sel|", "/* sum| */", "select 'cou|'", "select $$sel|$$" })
            Assert.Null(await Complete(sql));
        Assert.Equal(0, _provider.CatalogReads);
        Assert.Equal(0, _provider.FunctionReads);
    }

    [Theory]
    [InlineData("select * from sa|", "\"sales\".")]
    [InlineData("select * from sales.or|", "\"orders\"")]
    [InlineData("insert into sales.or|", "\"orders\"")]
    [InlineData("update sales.or|", "\"orders\"")]
    [InlineData("select * from customers c left join sales.or|", "\"orders\"")]
    [InlineData("select * from customers c, sales.or|", "\"orders\"")]
    [InlineData("select o.cu| from sales.orders as o", "\"customer_id\"")]
    [InlineData("select O.cu| from orders O", "\"customer_id\"")]
    [InlineData("select * from orders where cu|", "\"customer_id\"")]
    [InlineData("select * from orders group by cu|", "\"customer_id\"")]
    [InlineData("select * from orders order by cu|", "\"customer_id\"")]
    [InlineData("select count(cu|) from orders", "\"customer_id\"")]
    [InlineData("select left(cu|, 1) from orders", "\"customer_id\"")]
    [InlineData("select id as reference, o.cu| from orders o", "\"customer_id\"")]
    [InlineData("select o.\"cu| from orders o; select 42", "\"customer_id\"")]
    [InlineData("select o.\"cu\"| from orders o", "\"customer_id\"")]
    [InlineData("select * from orders o join customers c on c.i| = o.id", "\"id\"")]
    [InlineData("update orders set cu| = 1", "\"customer_id\"")]
    [InlineData("select o.| from public.orders o", "\"view_id\"")]
    [InlineData("select * from \"Odd.Schema\".|", "\"The \"\"View\"\"\"")]
    [InlineData("select \"A\".\"O|\" from \"Odd.Schema\".\"The \"\"View\"\"\" \"A\"", "\"Odd Name\"")]
    [InlineData("select ';'; select $$;$$, o.cu| from orders o; select * from customers o", "\"customer_id\"")]
    [InlineData("select 1 /* nested /* ; */ */; select cu| from orders", "\"customer_id\"")]
    public async Task Suggests_names_in_the_active_statement(string sql, string insertion)
    {
        var result = Assert.IsType<CompletionResult>(await Complete(sql));
        var identifier = Assert.Single(result.Items, i => i.Kind is not ("Keyword" or "Function"));
        Assert.Equal(insertion, identifier.InsertText);
        Assert.Same(identifier, result.Items[0]);
    }

    [Theory]
    [InlineData("select 'abc; o.|' from orders o")]
    [InlineData("select E'a\\'o.|' from orders o")]
    [InlineData("select $body$ o.| $body$ from orders o")]
    [InlineData("select * from orders where 1 = 2 -- o.|")]
    [InlineData("select * from orders where /* x /* y */ cu|")]
    [InlineData("select 1.| from orders")]
    [InlineData("select * from orders o; select o.|")]
    [InlineData("select orders.| from orders o")]
    [InlineData("select \"O\".| from orders o")]
    [InlineData("select unknown.| from orders")]
    [InlineData("select hidden.| from (select hidden.id from orders hidden) x")]
    [InlineData("select * from orders o, (select o.|) d")]
    [InlineData("select * from orders o where exists (select 1 from customers c) and c.|")]
    [InlineData("with x as (select * from orders o) select o.| from x")]
    [InlineData("with x as (select 'text (select o.|)' as c) select * from x")]
    [InlineData("with x as (select 1 as id) select * from x t where x.|")]
    [InlineData("select * from orders o union all select o.| from customers c")]
    public async Task Suppressed_contexts_do_no_io(string sql)
    {
        Assert.Empty((await Complete(sql))?.Items ?? []);
        Assert.Equal(0, _provider.CatalogReads);
    }

    [Fact]
    public async Task Cte_names_follow_declaration_order_and_do_not_leak_between_scopes()
    {
        const string definitions = "with recent as (select * from orders), next_cte as (select * from |) select * from next_cte";
        var body = await Complete(definitions);
        Assert.Equal(["recent"], body!.Items.Where(i => i.Kind == "CTE").Select(i => i.Name));
        var outer = await Complete(definitions.Replace("|", "recent") + " join |");
        Assert.Equal(["\"next_cte\"", "\"recent\""], outer!.Items.Where(i => i.Kind == "CTE").Select(i => i.InsertText));
        var nested = await Complete("select * from (with inner_cte as (select 1) select * from inner_cte) x join |");
        Assert.DoesNotContain(nested!.Items, i => i.Kind == "CTE");
        var separate = await Complete("with t as (select 1) select * from t; select * from |");
        Assert.DoesNotContain(separate!.Items, i => i.Kind == "CTE");
    }

    [Fact]
    public async Task Unqualified_cte_shadows_base_table_but_keeps_explicit_schema_access()
    {
        const string sql = "with orders as (select 1 as n) ";
        var local = Assert.Single((await Complete(sql + "select * from or|"))!.Items);
        Assert.Equal(("CTE", "\"orders\""), (local.Kind, local.InsertText));
        var physical = Assert.Single((await Complete(sql + "select * from public.or|"))!.Items);
        Assert.Equal(("View", "\"orders\""), (physical.Kind, physical.InsertText));
        Assert.Equal("n", Assert.Single((await Complete(sql + "select o.| from orders o"))!.Items).Name);
        Assert.Equal("view_id", Assert.Single((await Complete(sql + "select o.| from public.orders o"))!.Items).Name);
    }

    [Theory]
    [InlineData("select x.| from (select id from orders) x", "id")]
    [InlineData("select x.| from (select id, row_number() over (order by id) from orders) x", "id,row_number")]
    [InlineData("with changed as (update orders set customer_id = 2 returning id as updated_id) select c.| from changed c", "updated_id")]
    [InlineData("select x.| from (select o.id, c.id, c.name from orders o join customers c on c.id = o.customer_id) x", "name")]
    [InlineData("select x.| from (select o.id, max(o.id) AS latest, count(*) total from orders o) as x", "id,latest,total")]
    [InlineData("with x as (select distinct o.id as order_id, o.customer_id from orders o) select x.| from x", "customer_id,order_id")]
    [InlineData("with x as materialized (select 1 as n), y as not materialized (select n as amount from x) select y.| from y", "amount")]
    [InlineData("with x(a, b) as (select 1, 2) select y.| from x as y(first)", "b,first")]
    [InlineData("with \"X.Y\"(\"Num\", \"Two Words\") as (values (1, 2)) select a.| from \"X.Y\" a", "Num,Two Words")]
    [InlineData("with q as (select 1 + 2 as answer, 'a,b' as \"Label\") select q.| from q", "answer,Label")]
    [InlineData("with recursive r(n) as (values (1) union all select r.| from r) select * from r", "n")]
    [InlineData("with recursive r as (select 1 as n union all select r.| from r) select * from r", "n")]
    [InlineData("select x.| from (select 1 as first_name union all select 2 as other_name) x", "first_name")]
    [InlineData("select x.| from (select t.* from (select 1 as id, 2 as col) t) x", "col,id")]
    [InlineData("with q as (select 1 as a) select * from q where exists (with q as (select 2 as b) select q.| from q)", "b")]
    [InlineData("with q as (select 1 as a) select q.| from q where exists (with q as (select 2 as b) select * from q)", "a")]
    [InlineData("with q as (select 1 as a) select * from q where exists (select q.|)", "a")]
    [InlineData("select d.| from (select coalesce(a, b) AS \"a\"\"b\", count(*) from orders) d", "a\"b,count")]
    public async Task Named_outputs_are_inferred_without_catalog_reads(string sql, string names)
    {
        var result = Assert.IsType<CompletionResult>(await Complete(sql));
        Assert.Equal(names.Split(','), result.Items.Select(i => i.Name));
        Assert.Equal(0, _provider.CatalogReads);
    }

    [Theory]
    [InlineData("with x as (select * from orders) select x.| from x", "customer_id,id")]
    [InlineData("with x as (select sales.orders.* from sales.orders) select x.| from x", "customer_id,id")]
    [InlineData("select x.| from (select o.*, c.* from orders o join customers c on o.customer_id = c.id) x", "customer_id,name")]
    [InlineData("select d.| from (select * from (select * from orders) s) d", "customer_id,id")]
    [InlineData("with x(first) as (select * from orders) select x.| from x", "customer_id,first")]
    [InlineData("with x as (select o.* from orders o join customers c on c.id=o.id), y as (select x.*, 1 as n from x) select y.| from y", "customer_id,id,n")]
    [InlineData("select q.| from (select c.* from customers c) q", "id,name")]
    [InlineData("select * from (select o.| from orders as o) s", "customer_id,id")]
    [InlineData("select (select o.|) from orders o", "customer_id,id")]
    [InlineData("select * from orders o where exists (select 1 from customers c where o.|)", "customer_id,id")]
    [InlineData("select * from orders o where exists (select 1 from customers o where o.|)", "id,name")]
    [InlineData("select * from orders o cross join lateral (select o.|) x", "customer_id,id")]
    [InlineData("select * from orders o where id in (select c.| from customers c)", "id,name")]
    [InlineData("select coalesce((select c.| from customers c), 0) from orders o", "id,name")]
    [InlineData("with x as (select * from orders o where o.|", "customer_id,id")]
    [InlineData("select * from orders o where exists (select * from customers c where c.|", "id,name")]
    [InlineData("select * from orders o where exists (select | from customers c)", "customer_id,id,name")]
    [InlineData("select * from orders o union all select c.| from customers c", "id,name")]
    public async Task Wildcards_and_nested_scopes_resolve_visible_catalog_columns(string sql, string names)
    {
        var result = Assert.IsType<CompletionResult>(await Complete(sql));
        Assert.Equal(names.Split(','), Columns(result).Select(i => i.Name));
    }

    [Fact]
    public async Task Cte_and_table_columns_are_qualified_when_ambiguous()
    {
        var result = await Complete("with x as (select id from orders) select i| from x a join customers c on c.id = a.id");
        Assert.Equal(["\"a\".\"id\"", "\"c\".\"id\""], Columns(result!).Select(i => i.InsertText));
    }

    [Fact]
    public async Task Resolves_both_relations_and_self_join_ambiguity()
    {
        var relations = await Complete("select * from or|");
        Assert.Equal(["\"public\".\"orders\"", "\"sales\".\"orders\""], relations!.Items.Select(i => i.InsertText));
        var columns = await Complete("select | from sales.orders o join sales.customers c on o.customer_id = c.id");
        Assert.Equal(["\"customer_id\"", "\"c\".\"id\"", "\"o\".\"id\"", "\"name\""], Columns(columns!).Select(i => i.InsertText));
        var self = await Complete("select i| from orders a, orders b");
        Assert.Equal(["\"a\".\"id\"", "\"b\".\"id\""], Columns(self!).Select(i => i.InsertText));
    }

    [Fact]
    public async Task Same_named_sources_in_different_schemas_have_distinct_labels_and_qualifiers()
    {
        _provider.CompletionColumns[("public", "orders")] = ["id"];
        var result = await Complete("select i| from public.orders, sales.orders");
        Assert.Equal(["public.orders", "sales.orders"], Columns(result!).Select(i => i.Source));
        Assert.Equal(["\"public\".\"orders\".\"id\"", "\"sales\".\"orders\".\"id\""], Columns(result!).Select(i => i.InsertText));
    }

    [Fact]
    public async Task Replaces_a_full_quoted_token_and_preserves_the_qualifier()
    {
        const string script = "select o.\"cu|st\" from orders o";
        var result = (await Complete(script))!;
        Assert.Equal("select o.\"customer_id\" from orders o", script.Replace("|", "")
            .Remove(result.Start, result.Length).Insert(result.Start, Assert.Single(result.Items).InsertText));
    }

    [Fact]
    public async Task Typing_filters_locally_and_only_loads_the_qualified_source()
    {
        Assert.Null(await Complete("select c| from orders", automatic: true));
        Assert.Equal(0, _provider.CatalogReads);
        await Complete("select o.| from sales.orders o, sales.customers c", automatic: true);
        Assert.Equal(3, _provider.CatalogReads); // schemas, sales, orders columns
        await Complete("select o.cu| from sales.orders o", automatic: true);
        Assert.Equal(3, _provider.CatalogReads);
    }

    [Fact]
    public async Task Cancelled_waiter_does_not_cancel_the_shared_load_and_errors_are_retryable()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _provider.BeforeCatalogRead = t => gate.Task.WaitAsync(t);
        using var first = new CancellationTokenSource();
        var pending = Complete("select * from sales.|", first.Token);
        var next = Complete("select * from sales.or|");
        first.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(1, _provider.CatalogReads);
        gate.SetException(new InvalidOperationException("denied"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => next);
        _provider.BeforeCatalogRead = null;
        Assert.Single((await Complete("select * from sales.or|"))!.Items);
    }

    [Fact]
    public async Task Large_catalog_is_filtered_before_limiting_the_list()
    {
        _provider.Tree["sales"] = Enumerable.Range(0, 10_000)
            .Select(i => new DbObjectNode(DbObjectKind.Table, $"t{i:D5}", "sales")).ToArray();
        Assert.Equal(100, (await Complete("select * from sales.|"))!.Items.Count);
        Assert.Equal("t09999", Assert.Single((await Complete("select * from sales.t09999|"))!.Items).Name);
    }
}
