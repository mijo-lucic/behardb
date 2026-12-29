using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using BeharDB.Providers.ContractTests;

namespace BeharDB.Core.Tests;

public class TableDataReaderTests
{
    private static readonly TablePageRequest Request = new("shop", "orders") { OrderBy = [new SortColumn("id")], Limit = 3, Offset = 6 };

    private readonly FakeDatabaseProvider _provider = new();

    private async Task<TablePage> ReadAsync(params QueryEvent[] events)
    {
        _provider.Execute = (_, _) => events.ToAsyncEnumerable();
        await using var session = await _provider.OpenSessionAsync(new ConnectionProfile { Name = "dev", ProviderId = "fake" });
        return await TableDataReader.ReadPageAsync(session, _provider.Dialect, Request);
    }

    private static RowBatch Rows(params int[] ids) => new(ids.Select(i => new object?[] { i }).ToList());

    private static readonly ResultSetStarted Started = new([new ColumnInfo("id", "integer", typeof(int))]);

    [Fact]
    public async Task Extra_row_means_another_page_and_is_not_returned()
    {
        var page = await ReadAsync(Started, Rows(1, 2), Rows(3, 4), new StatementCompleted(0, TimeSpan.FromMilliseconds(5)));

        Assert.True(page.HasMore);
        Assert.Equal([1, 2, 3], page.Rows.Select(r => r[0]));
        Assert.Equal("id", Assert.Single(page.Columns).Name);
        Assert.Equal(5, page.Elapsed.TotalMilliseconds);
        Assert.Equal(["page shop.orders order [id] limit 4 offset 6"], _provider.Executed);
        Assert.True(_provider.LastOptions!.SingleStatement); // the filter is free text
    }

    [Fact]
    public async Task Exactly_full_page_is_the_last_one()
    {
        var page = await ReadAsync(Started, Rows(1, 2, 3), new StatementCompleted(0, TimeSpan.Zero));

        Assert.False(page.HasMore);
        Assert.Equal(3, page.Rows.Count);
    }

    [Fact]
    public async Task Empty_table_still_has_its_columns()
    {
        var page = await ReadAsync(Started, new StatementCompleted(0, TimeSpan.Zero));

        Assert.False(page.HasMore);
        Assert.Empty(page.Rows);
        Assert.Single(page.Columns);
    }

    [Fact]
    public async Task Failure_part_way_through_returns_no_partial_page()
    {
        var ex = await Assert.ThrowsAsync<StatementFailedException>(
            () => ReadAsync(Started, Rows(1), new QueryFailed("permission denied", "42501", null)));

        Assert.Equal("permission denied", ex.Message);
        Assert.Equal("42501", ex.Failure.SqlState);
    }
}
