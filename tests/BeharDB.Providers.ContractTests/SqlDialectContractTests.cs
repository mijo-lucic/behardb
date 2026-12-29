using BeharDB.Providers.Abstractions;
using Xunit;

namespace BeharDB.Providers.ContractTests;

/// <summary>
/// Behaviour every provider's dialect must have. A provider test project derives
/// from this class and supplies its dialect.
/// </summary>
public abstract class SqlDialectContractTests
{
    protected abstract ISqlDialect Dialect { get; }

    [Fact]
    public void Splits_script_on_semicolons()
    {
        var statements = Dialect.SplitStatements("select 1; select 2;");

        Assert.Equal(["select 1", "select 2"], statements.Select(s => s.Text));
    }

    [Fact]
    public void Empty_or_blank_script_has_no_statements()
    {
        Assert.Empty(Dialect.SplitStatements(""));
        Assert.Empty(Dialect.SplitStatements("  \r\n ; ;\n"));
    }

    [Fact]
    public void Ignores_semicolons_in_string_literals_and_comments()
    {
        var statements = Dialect.SplitStatements("select ';' ; -- a;b\nselect /* ; */ 2");

        Assert.Equal(2, statements.Count);
        Assert.Equal("select ';'", statements[0].Text);
    }

    [Fact]
    public void Reports_where_each_statement_starts()
    {
        const string script = "select 1;\n  select 2";

        var statements = Dialect.SplitStatements(script);

        Assert.Equal(0, statements[0].StartOffset);
        Assert.Equal(script.IndexOf("select 2", StringComparison.Ordinal), statements[1].StartOffset);
    }

    [Fact]
    public void Quoted_identifier_wraps_the_name()
    {
        string quoted = Dialect.QuoteIdentifier("Order Items");

        Assert.NotEqual("Order Items", quoted);
        Assert.Contains("Order Items", quoted);
    }

    [Fact]
    public void Page_query_is_one_statement_that_quotes_every_name()
    {
        const string hostile = "x; drop table y";

        var query = Dialect.BuildPageQuery(new TablePageRequest(hostile, hostile) { OrderBy = [new SortColumn(hostile)], Limit = 10 });

        Assert.Equal(query.Text, Assert.Single(Dialect.SplitStatements(query.Text)).Text);
        Assert.Equal(4, query.Text.Split(Dialect.QuoteIdentifier(hostile)).Length); // schema, table, order
    }

    [Fact]
    public void Table_query_is_one_statement_that_quotes_every_name_and_can_be_paged()
    {
        const string hostile = "x; drop table y";
        var request = new TablePageRequest(hostile, hostile) { OrderBy = [new SortColumn(hostile)], Limit = 10 };

        string query = Dialect.BuildTableQuery(request);

        Assert.Equal(query, Assert.Single(Dialect.SplitStatements(query)).Text);
        Assert.Equal(4, query.Split(Dialect.QuoteIdentifier(hostile)).Length); // schema, table, order
        Assert.Contains(query, Dialect.BuildPageQuery(request with { Query = query, OrderBy = [] }).Text);
    }
}
