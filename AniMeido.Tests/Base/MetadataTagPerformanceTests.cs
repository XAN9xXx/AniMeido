using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed partial class MetadataDataSourceTests
{
    [Theory]
    [InlineData(200)]
    [InlineData(2_000)]
    [Trait("Category", "Performance")]
    public async Task TagRange_PreservesAllResults_WithLargeCatalog(int count)
    {
        await CreateBaseTablesAsync();
        var briefs = Enumerable.Range(1, count).Select(id => Brief(id, "2026-04-01", 8, id)).ToArray();
        using var handler = TagHandler(briefs);
        using var client = Client(handler);
        var source = Source(client);
        await using var search = new TagSearchResults(source);

        var cold = await search.LoadAsync("科幻", 2025, 2026, default);
        Assert.Equal(count, cold.Count);
        var requests = handler.GetPaths.Count(path => path.StartsWith("/v1/works?ids=", StringComparison.Ordinal));
        var cost = await OperationSamples.MeasureAsync(
            () => search.LoadAsync("科幻", 2025, 2026, default),
            results => Assert.Equal(cold.Select(item => item.ID), results.Select(item => item.ID)),
            warmups: 0);
        output.WriteLine($"Tag range warm; works={count}; years=2025..2026; runs={OperationSamples.Rounds}; " +
            $"median={cost.MedianMilliseconds:F2}ms; allocated median={cost.MedianBytes} bytes; cold work requests={requests}");
    }
}
