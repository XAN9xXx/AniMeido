using AniMeido.Plugin.Base.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace AniMeido.Tests;

[Collection(DevDataRootCollection.Name)]
public sealed class PendingReviewPerformanceTests(ITestOutputHelper output) : DbTestBase
{
    [Theory]
    [InlineData(1_000)]
    [InlineData(10_000)]
    [Trait("Category", "Performance")]
    public async Task LocalTargets_PreserveAllIdentities_WithLargeArchiveHistory(int entries)
    {
        await RunProductionMigrationAsync();
        var history = new ArchiveHistoryFixture(DbFactory, entries);
        await history.SeedAsync();

        var service = new PendingReviewService(DbFactory,
            new PersonalIdRemapService(DbFactory, NullLogger<PersonalIdRemapService>.Instance));
        var cost = await OperationSamples.MeasureAsync(() => service.GetLocalTargetsAsync(), targets =>
        {
            Assert.Equal(100, targets.Count);
            Assert.Equal(Enumerable.Range(1, 100), targets.Select(item => item.AnimeId));
        }, warmups: 1);
        await history.AssertEntriesAsync(0);
        output.WriteLine($"GetLocalTargets warm; archives=100; entries={entries}; body=512 chars; runs={OperationSamples.Rounds}; " +
            $"median={cost.MedianMilliseconds:F2}ms; allocated median={cost.MedianBytes} bytes; max={cost.Times.Max():F2}ms");
    }
}
