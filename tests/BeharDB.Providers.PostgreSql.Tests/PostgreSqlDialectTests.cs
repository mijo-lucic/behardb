using BeharDB.Providers.Abstractions;
using BeharDB.Providers.ContractTests;

namespace BeharDB.Providers.PostgreSql.Tests;

public class PostgreSqlDialectTests : SqlDialectContractTests
{
    protected override ISqlDialect Dialect { get; } = new PostgreSqlDialect();

    [Fact]
    public void Keeps_dollar_quoted_bodies_whole()
    {
        const string script = """
            create function f() returns int as $body$ begin; return 1; end $body$ language plpgsql;
            do $$ begin perform 1; end $$;
            select $1;
            """;

        var statements = Dialect.SplitStatements(script);

        Assert.Equal(3, statements.Count);
        Assert.EndsWith("language plpgsql", statements[0].Text);
    }

    [Fact]
    public void Block_comments_nest()
    {
        var statements = Dialect.SplitStatements("select 1 /* a /* b; */ c; */; select 2");

        Assert.Equal(2, statements.Count);
    }

    [Fact]
    public void Quotes_identifiers_with_double_quotes()
    {
        Assert.Equal("\"a\"\"b\"", Dialect.QuoteIdentifier("a\"b"));
    }

    [Fact]
    public void Page_query_keeps_the_filter_apart_from_the_rest()
    {
        var request = new TablePageRequest("shop", "orders") { Filter = "a or b -- note", OrderBy = [new SortColumn("id")], Limit = 5 };

        Assert.Equal(
            "select * from \"shop\".\"orders\" where (\na or b -- note\n) order by \"id\" limit 5 offset 0",
            Dialect.BuildPageQuery(request).Text);
    }

    [Fact]
    public void Page_query_of_typed_sql_keeps_it_apart_from_the_rest()
    {
        var request = new TablePageRequest("shop", "orders")
        {
            Query = "select 1 as id -- note", Filter = "id > 0", OrderBy = [new SortColumn("id")], Limit = 5,
        };

        Assert.Equal(
            "select * from (\nselect 1 as id -- note\n) as query where (\nid > 0\n) order by \"id\" limit 5 offset 0",
            Dialect.BuildPageQuery(request).Text);
    }

    [Fact]
    public void Filter_quotes_names_and_values()
    {
        Assert.Equal("\"id\" = '5'", Dialect.BuildFilter([("id", "5")]));
        Assert.Equal(
            """"
            "Order ""Id""" = 'it''s; --' and "path" = E'c:\\''x\\'
            """",
            Dialect.BuildFilter([("Order \"Id\"", "it's; --"), ("path", @"c:\'x\")]));
    }

    [Fact]
    public void Table_query_shows_the_filter_and_order_but_not_the_page()
    {
        var request = new TablePageRequest("shop", "orders") { Limit = 5, Offset = 10 };

        Assert.Equal("select *\nfrom \"shop\".\"orders\"", Dialect.BuildTableQuery(request));
        Assert.Equal(
            "select *\nfrom \"shop\".\"orders\"\nwhere total > 5 -- note\norder by \"total\" desc, \"id\"",
            Dialect.BuildTableQuery(request with
            {
                Filter = "total > 5 -- note", OrderBy = [new SortColumn("total", Descending: true), new SortColumn("id")],
            }));
    }

    [Fact]
    public void Page_query_orders_by_the_key_only_when_there_is_one()
    {
        var request = new TablePageRequest("shop", "Order Items") { Limit = 501, Offset = 1000 };

        Assert.Equal(
            "select * from \"shop\".\"Order Items\" limit 501 offset 1000",
            Dialect.BuildPageQuery(request).Text);
        Assert.Equal(
            "select * from \"shop\".\"Order Items\" order by \"order_id\" desc, \"line\" limit 501 offset 1000",
            Dialect.BuildPageQuery(request with { OrderBy = [new SortColumn("order_id", Descending: true), new SortColumn("line")] }).Text);
    }

    [Theory]
    [InlineData("set search_path to shop", true)]
    [InlineData("RESET ALL", true)]
    [InlineData("-- a\n/* b /* c */ */ Set x = 1", true)]
    [InlineData("settle()", false)]
    [InlineData("update t set a = 1", false)]
    [InlineData("/* set */ delete from t", false)]
    [InlineData("-- set", false)]
    [InlineData("", false)]
    public void Settings_are_told_by_their_first_word(string statement, bool expected) =>
        Assert.Equal(expected, PostgreSqlDialect.IsSetting(statement));
}
