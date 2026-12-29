using AniMeido.Plugin.Base.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace AniMeido.Tests;

[Collection(DevDataRootCollection.Name)]
public sealed class PublicIdCheckPerformanceTests(ITestOutputHelper output) : DbTestBase
{
    [Theory]
    [InlineData(1_000, false)]
    [InlineData(10_000, false)]
    [InlineData(1_000, true)]
    [InlineData(10_000, true)]
    [Trait("Category", "Performance")]
    public async Task SingleWorkCheckKeepsEveryEntryWithItsWork(int entries, bool merged)
    {
        await RunProductionMigrationAsync();
        var history = new ArchiveHistoryFixture(DbFactory, entries);
        await history.SeedAsync();

        using var handler = new PublicIdCheckHandler();
        if (merged) handler.Work = id => ("merged", id + 100);
        using var http = handler.Client();
        var metadata = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, http, new CacheService(DbFactory));
        var remap = new PersonalIdRemapService(DbFactory, NullLogger<PersonalIdRemapService>.Instance);
        await using var checker = new PublicIdCheckService(DbFactory, http, metadata, remap,
            NullLogger<PublicIdCheckService>.Instance);
        // 改写后的旧 ID 已不在个人库中。每轮选一个仍有记录的 ID，避免只测到空请求。
        const int warmups = 1;
        var next = 1;
        var cost = await OperationSamples.MeasureAsync(() => checker.CheckAsync("v1", merged ? next++ : 1), warmups);

        const int checks = warmups + OperationSamples.Rounds;
        var requested = merged ? Enumerable.Range(1, checks) : Enumerable.Repeat(1, checks);
        Assert.Equal(requested, handler.Paths.Select(path => Assert.Single(PublicIdCheckHandler.Ids(path))));
        await history.AssertEntriesAsync(merged ? checks : 0);
        output.WriteLine("Single-work check; merged={3}; archives=100; entries={0}; body=512 chars; warm; " +
            "{4}-run median={1:F3} ms / {2:N0} B", entries, cost.MedianMilliseconds, cost.MedianBytes, merged, OperationSamples.Rounds);
    }
}
