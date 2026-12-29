using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Text.Json;

namespace AniMeido.Tests;

public sealed partial class MetadataDataSourceTests
{
    [Fact]
    public async Task Mine_ThirtyColdCardsUseOneBatchAndReuseItAcrossVisits()
    {
        await TrackMineAsync(Enumerable.Range(1, 30));
        using var handler = new StubHandler(Cards);
        using var client = Client(handler);
        var remote = Source(client);

        for (var visit = 0; visit < 2; visit++)
        {
            var vm = Mine(remote);
            await vm.LoadAsync();
            Assert.False(vm.IsError, vm.ErrorMessage);
            Assert.Equal(30, vm.Entries.Count);
            Assert.Equal(Enumerable.Range(1, 30), vm.Entries.Select(e => e.Anime.ID).Order());
            Assert.Equal("作品1", vm.Entries.Single(e => e.Anime.ID == 1).Anime.Title);
            Assert.Null(vm.Entries.Single(e => e.Anime.ID == 1).Anime.AirDate);
            Assert.Null(vm.Entries.Single(e => e.Anime.ID == 1).Anime.Score);
        }

        Assert.Equal("/v1/works?ids=" + string.Join(',', Enumerable.Range(1, 30)), Assert.Single(handler.GetPaths));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Mine_OnlyMissingCardsUseTheBatchHeaderWithoutASeparateVersionRequest()
    {
        await TrackMineAsync([1, 2, 3]);
        var cache = new CacheService(DbFactory);
        var fresh = TimeSpan.FromHours(1);
        await cache.SetCacheAsync(MetadataDataSource.VersionCacheKey, Version1, fresh);
        await cache.SetCacheAsync("metadata:detail:1", JsonSerializer.Serialize(new { data = Work(1) }), fresh);
        using var handler = new StubHandler(_ => Reply(new
        {
            dataVersion = Version1, items = new[] { Work(3), Work(2) }
        }, Version2));
        using var client = Client(handler);
        var source = Source(client, cache);
        var changes = new List<string>();
        source.DataVersionChanged += changes.Add;
        var vm = Mine(source);
        await vm.LoadAsync();

        Assert.Equal([1, 2, 3], vm.Entries.Select(e => e.Anime.ID).Order());
        Assert.Equal(("GET", "/v1/works?ids=2,3"), Assert.Single(handler.Requests));
        Assert.Equal([Version2], changes);
        Assert.Equal(Version2, await cache.GetCacheAsync(MetadataDataSource.VersionCacheKey));
        var saved = $"metadata:works:2,3:data:{Version2}";
        Assert.NotNull(await cache.GetCacheAsync(saved));
        Assert.Null(await cache.GetCacheAsync($"metadata:works:2,3:data:{Version1}"));
        Assert.Equal(saved, await cache.GetCacheAsync("metadata:works:2,3:last"));

        // 其他入口照常先核对版本。重启后可用同一份批量响应，不需要重复下载。
        using var other = new StubHandler(_ => throw new HttpRequestException()) { Version = Version2 };
        using var restarted = Client(other);
        var summaries = await Source(restarted, cache).GetWorkSummariesAsync([3, 2], default);
        Assert.Equal([3, 2], summaries.Select(work => work.ID));
        Assert.Equal(("HEAD", "/v1/works?limit=1"), Assert.Single(other.Requests));
    }

    [Fact]
    public async Task Mine_ConcurrentColdBatchesRecheckTheReceivedVersionAndKeepTheirOwnOrder()
    {
        await CreateBaseTablesAsync();
        using var handler = new StubHandler(async (request, token) =>
        {
            await Task.Delay(30, token);
            return Cards(request);
        });
        using var client = Client(handler);
        var source = Source(client);
        var results = await Task.WhenAll(source.GetTrackedCardsAsync([2, 1], default),
            source.GetTrackedCardsAsync([1, 2], default));
        Assert.Equal([2, 1], results[0].Select(work => work.ID));
        Assert.Equal([1, 2], results[1].Select(work => work.ID));
        Assert.Equal(("GET", "/v1/works?ids=1,2"), Assert.Single(handler.Requests));
    }

    [Fact]
    public async Task Mine_MissingVersionHeaderDoesNotTrustTheBodyOrSaveTheBatch()
    {
        await TrackMineAsync([1, 2]);
        var cache = new CacheService(DbFactory);
        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { dataVersion = Version1, items = new[] { Work(1), Work(2) } })),
        });
        using var client = Client(handler);
        var vm = Mine(Source(client, cache));
        await vm.LoadAsync();
        Assert.True(vm.IsError);
        Assert.Empty(vm.Entries);
        Assert.Null(await cache.GetCacheAsync(MetadataDataSource.VersionCacheKey));
        Assert.Null(await cache.GetCacheAsync("metadata:works:1,2:last"));
        Assert.Equal(("GET", "/v1/works?ids=1,2"), Assert.Single(handler.Requests));
    }

    [Fact]
    public async Task Mine_FailedBatchStillFallsBackToTheLastSuccessfulVersion()
    {
        await TrackMineAsync([1, 2]);
        var cache = new CacheService(DbFactory);
        await cache.SetCacheAsync(MetadataDataSource.VersionCacheKey, Version2, TimeSpan.FromHours(1));
        var old = $"metadata:works:1,2:data:{Version1}";
        var expired = TimeSpan.FromMinutes(-1);
        await cache.SetCacheAsync(old, JsonSerializer.Serialize(new { items = new[] { Work(2), Work(1) } }), expired);
        await cache.SetCacheAsync("metadata:works:1,2:last", old, expired);
        using var handler = new StubHandler(_ => throw new HttpRequestException("offline")) { Version = Version2 };
        using var client = Client(handler);
        var vm = Mine(Source(client, cache));
        await vm.LoadAsync();
        Assert.False(vm.IsError, vm.ErrorMessage);
        Assert.Equal([1, 2], vm.Entries.Select(e => e.Anime.ID).Order());
        Assert.Equal(("GET", "/v1/works?ids=1,2"), Assert.Single(handler.Requests));
        Assert.Null(await cache.GetCacheAsync(old));
        Assert.Equal(Version2, await cache.GetCacheAsync(MetadataDataSource.VersionCacheKey));
    }

    [Fact]
    public async Task Mine_MovingOneOfThirtyWorksKeepsBothGroupsAvailableWithoutNetwork()
    {
        await TrackMineAsync(Enumerable.Range(1, 30));
        using var handler = new StubHandler(Cards);
        using var client = Client(handler);
        await Mine(Source(client)).LoadAsync();
        Assert.Single(handler.GetPaths);
        await new TrackingService(DbFactory).SetStatusAsync(19, AnimeTrackingStatus.Completed);

        using var offline = new StubHandler(_ => throw new HttpRequestException("offline"));
        using var restarted = Client(offline);
        var vm = Mine(Source(restarted));
        await vm.LoadAsync();
        Assert.Equal(Enumerable.Range(1, 30).Except([19]), vm.Entries.Select(e => e.Anime.ID).Order());
        await vm.SelectSectionAsync(vm.StatusSections.Single(s => s.Status == AnimeTrackingStatus.Completed));
        Assert.Equal("作品19", Assert.Single(vm.Entries).Anime.Title);
        Assert.Empty(offline.Requests);
    }

    [Fact]
    public async Task Mine_ChangedGroupUsesOnlyRequestedFreshCardsFromTheSameDataVersion()
    {
        await TrackMineAsync([1, 2, 3, 4, 5, 6]);
        var cache = new CacheService(DbFactory);
        var fresh = TimeSpan.FromHours(1);
        await cache.SetCacheAsync(MetadataDataSource.VersionCacheKey, Version2, fresh);
        await cache.SetCacheAsync($"metadata:works:1,2,7:data:{Version2}",
            JsonSerializer.Serialize(new { items = new[] { Work(1), Work(2), Work(3), Work(7) } }), fresh);
        await cache.SetCacheAsync($"metadata:works:4,7:data:{Version1}",
            JsonSerializer.Serialize(new { items = new[] { Work(4) } }), fresh);
        await cache.SetCacheAsync($"metadata:works:5,7:data:{Version2}",
            JsonSerializer.Serialize(new { items = new[] { Work(5) } }), TimeSpan.FromSeconds(-1));
        await cache.SetCacheAsync($"metadata:works:6,7:data:{Version2}", "not-json", fresh);

        using var handler = new StubHandler(r =>
            Reply(new { items = Query(r, "ids").Split(',').Select(id => Work(int.Parse(id))) }, Version2))
            { Version = Version2 };
        using var client = Client(handler);
        var vm = Mine(Source(client, cache));
        await vm.LoadAsync();
        Assert.Equal(Enumerable.Range(1, 6), vm.Entries.Select(e => e.Anime.ID).Order());
        Assert.Equal("/v1/works?ids=3,4,5,6", Assert.Single(handler.GetPaths));
    }

    [Fact]
    public async Task Mine_OneSlowWorkDoesNotHoldBackTheOtherTwentyNineOrReorderThemOnArrival()
    {
        await TrackMineAsync(Enumerable.Range(1, 30));
        var cache = new CacheService(DbFactory);
        for (var id = 1; id < 30; id++)
            await cache.SetCacheAsync($"metadata:detail:{id}", JsonSerializer.Serialize(new { data = Work(id) }), TimeSpan.FromHours(1));
        var request = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new StubHandler(async (r, ct) =>
        {
            request.TrySetResult();
            await release.Task.WaitAsync(ct);
            return Cards(r);
        });
        using var client = Client(handler);
        var vm = Mine(Source(client, cache));
        var loading = vm.LoadAsync();
        var budget = TimeSpan.FromSeconds(5);
        try
        {
            await request.Task.WaitAsync(budget);
            using (var exclusive = DbFactory.Access.BeginExclusive())
                Assert.True(exclusive.WaitForDrainAsync(default).IsCompletedSuccessfully);
            Assert.True(vm.IsLoading);
            Assert.False(vm.HasNoEntries);
            Assert.Equal("追番中", vm.HeaderText);
            Assert.Equal(29, vm.Entries.Count(entry => entry.Anime.Title.StartsWith("作品", StringComparison.Ordinal)));
            var ids = vm.Entries.Select(item => item.Anime.ID).ToArray();
            var before = vm.Entries.Single(e => e.Anime.ID == 1);
            Assert.Equal(30, ids.Length);
            release.SetResult();
            await loading.WaitAsync(budget);
            Assert.Equal(ids, vm.Entries.Select(item => item.Anime.ID));
            Assert.Same(before, vm.Entries.Single(e => e.Anime.ID == 1));
            Assert.Equal("作品30", vm.Entries.Single(e => e.Anime.ID == 30).Anime.Title);
            Assert.False(vm.IsLoading);
            Assert.Single(handler.GetPaths);
        }
        finally
        {
            release.TrySetResult();
            await loading.WaitAsync(budget);
        }
    }

    [Fact]
    public async Task Mine_LargeListsCanReuseTheSameRecentFirstBatchesAfterRestart()
    {
        await TrackMineAsync(Enumerable.Range(1, 103));
        var cache = new CacheService(DbFactory);
        using var handler = new StubHandler(Cards);
        using var client = Client(handler);
        var first = Mine(Source(client, cache));
        await first.LoadAsync();
        Assert.Equal(103, first.Entries.Count);
        Assert.Equal(2, handler.GetPaths.Count);
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.GetPaths, path => Assert.InRange(path.Split(',').Length, 1, 100));
        using var offline = new StubHandler(_ => throw new HttpRequestException("offline"));
        using var restarted = Client(offline);
        var vm = Mine(Source(restarted, cache));
        await vm.LoadAsync();
        Assert.Equal(first.Entries.Select(x => x.Anime.ID), vm.Entries.Select(x => x.Anime.ID));
        Assert.Empty(offline.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Mine_PendingCardsCannotBeEditedAndSortOrCancelDoesNotPublishIntermediateOrders(bool cancel)
    {
        await TrackMineAsync([1, 2, 3, 4]);
        var cache = new CacheService(DbFactory);
        foreach (var id in new[] { 1, 3 })
            await cache.SetCacheAsync($"metadata:detail:{id}", JsonSerializer.Serialize(new { data = Work(id) }), TimeSpan.FromHours(1));
        var request = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new StubHandler(async (r, ct) =>
        {
            request.TrySetResult();
            await release.Task.WaitAsync(ct);
            return Cards(r);
        });
        using var client = Client(handler);
        var vm = Mine(Source(client, cache));
        var loading = vm.LoadAsync();
        var budget = TimeSpan.FromSeconds(5);
        try
        {
            await request.Task.WaitAsync(budget);
            Assert.True(vm.HasPendingCards);
            Assert.Equal(default, await vm.ChangeStatusAsync(vm.Entries.Where(e => e.IsPending).ToArray(), null));
            Assert.Equal(4, (await new TrackingService(DbFactory).GetAllTrackingAsync()).Count);
            if (cancel)
            {
                vm.CancelPendingLoads();
                release.SetResult();
                await loading.WaitAsync(budget);
                Assert.Equal([1, 3], vm.Entries.Select(e => e.Anime.ID).Order());
            }
            else
            {
                var changes = 0;
                vm.Entries.CollectionChanged += (_, _) => changes++;
                vm.SetSortKey(MineSortKey.Title);
                Assert.Equal(0, changes);
                release.SetResult();
                await loading.WaitAsync(budget);
                Assert.Equal([1, 2, 3, 4], vm.Entries.Select(e => e.Anime.ID));
                Assert.Equal(1, changes);
            }
            Assert.False(vm.HasPendingCards);
            Assert.False(vm.IsLoading);
        }
        finally
        {
            release.TrySetResult();
            await loading.WaitAsync(budget);
        }
    }

    [Fact]
    public async Task Mine_AfterOpeningOneDetailTheOriginalBatchStillWorksOffline()
    {
        await TrackMineAsync([1, 2, 3]);
        var cache = new CacheService(DbFactory);
        using var handler = new StubHandler(Cards);
        using var client = Client(handler);
        var remote = Source(client, cache);
        await Mine(remote).LoadAsync();
        await cache.SetCacheAsync("metadata:detail:2", JsonSerializer.Serialize(new
        {
            data = new { id = 2, names = new[] { new { kind = "main", lang = "ja", text = "更新后的标题" } } },
        }), TimeSpan.FromHours(1));

        using var offline = new StubHandler(_ => throw new HttpRequestException("offline"));
        using var restarted = Client(offline);
        var vm = Mine(Source(restarted, cache));
        await vm.LoadAsync();
        Assert.Equal(3, vm.Entries.Count);
        Assert.Equal("更新后的标题", vm.Entries.Single(e => e.Anime.ID == 2).Anime.Title);
        Assert.Empty(offline.Requests);
    }

    [Fact]
    public async Task Mine_LocalSnapshotsAndDetailsPrecedeRemoteCardsAndPreserveIdentity()
    {
        await TrackMineAsync([-7, 1, 2, 3, 4, 5, 6]);
        using (var db = await DbFactory.OpenAsync())
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO legacy_anime_refs VALUES(-7,7,'conflict','保留标题','2026-12-01',NULL);
                INSERT INTO public_id_issues VALUES(2,'deactivated',NULL,'已停用标题','2026-12-01',NULL);
                """;
            await cmd.ExecuteNonQueryAsync();
        }
        var cache = new CacheService(DbFactory);
        foreach (var (id, resolved) in new[] { (1, 1), (2, 2), (3, 43) })
            await cache.SetCacheAsync($"metadata:detail:{id}", JsonSerializer.Serialize(new { data = Work(resolved) }), TimeSpan.FromHours(1));

        using var handler = new StubHandler(r => r.RequestUri!.AbsolutePath switch
        {
            "/v1/works" => Reply(new { items = new object[] { Work(5), Work(4), new { id = 6, status = "merged", mergedInto = 46 }, Work(99) } }),
            "/v1/works/6" => Reply(new { code = "merged", mergedInto = 46 }, status: HttpStatusCode.NotFound),
            _ => Cards(r),
        });
        using var client = Client(handler);
        var remote = Source(client, cache);
        await remote.GetCurrentDataVersionAsync(default);
        var vm = Mine(remote);
        await vm.LoadAsync();
        var works = vm.Entries.ToDictionary(e => e.Anime.ID, e => e.Anime);
        Assert.Equal(7, works.Count);
        Assert.Equal("保留标题", works[-7].Title);
        Assert.Equal("已停用标题", works[2].Title);
        Assert.True(PersonalAnimeDataSource.IsUnavailable(works[2]));
        Assert.Equal("作品1", works[1].Title);
        Assert.Equal("作品43", works[3].Title);
        Assert.Equal("作品46", works[6].Title);
        Assert.True(remote.ExpandKnownMergedIds([3, 6]).SetEquals([3, 6, 43, 46]));
        Assert.Equal(["/v1/works?ids=4,5,6", "/v1/works/6", "/v1/works/46"], handler.GetPaths);
    }

    [Fact]
    public async Task Mine_FreshDetailsDoNotRequireEvenAVersionCheck()
    {
        await TrackMineAsync([1, 2, 3]);
        var cache = new CacheService(DbFactory);
        for (var id = 1; id <= 3; id++)
            await cache.SetCacheAsync($"metadata:detail:{id}", JsonSerializer.Serialize(new { data = Work(id) }), TimeSpan.FromHours(1));
        using var handler = new StubHandler(_ => throw new HttpRequestException());
        using var client = Client(handler);
        var vm = Mine(Source(client, cache));
        await vm.LoadAsync();
        Assert.Equal(3, vm.Entries.Count);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Mine_OfflineBatchReusesExpiredDetailWithoutRetryingEveryWork()
    {
        await TrackMineAsync([1, 2, 3, 4]);
        var cache = new CacheService(DbFactory);
        await cache.SetCacheAsync("metadata:detail:1", JsonSerializer.Serialize(new { data = Work(1) }), TimeSpan.FromMinutes(-1));
        await cache.SetCacheAsync("metadata:detail:2", JsonSerializer.Serialize(new { data = Work(2) }), TimeSpan.FromHours(1));
        // 清理还没运行时，批量降级也只允许使用过期未满 30 天的详情。
        await cache.SetCacheAsync("metadata:detail:3", JsonSerializer.Serialize(new { data = Work(3) }), TimeSpan.FromDays(-31));
        Assert.Null(await cache.GetCacheAllowExpiredAsync("metadata:detail:3"));
        using var handler = new StubHandler(_ => throw new HttpRequestException("offline"));
        using var client = Client(handler);
        var vm = Mine(Source(client, cache));
        await vm.LoadAsync();
        Assert.Equal([1, 2], vm.Entries.Select(e => e.Anime.ID).Order());
        Assert.Equal("/v1/works?ids=1,3,4", Assert.Single(handler.GetPaths));
        Assert.True(vm.IsError);
        Assert.False(vm.HasNoEntries);
    }

    [Theory]
    [InlineData(2, "/v1/works/2")]
    [InlineData(3, "/v1/works?ids=2,3")]
    public async Task Mine_OnlyAfterFailureRecoversMissingCardsFromTheOriginalRetainedBatch(int size, string request)
    {
        await TrackMineAsync(Enumerable.Range(1, size));
        var cache = new CacheService(DbFactory);
        await cache.SetCacheAsync(MetadataDataSource.VersionCacheKey, Version2, TimeSpan.FromDays(1));
        await cache.SetCacheAsync("metadata:detail:1", JsonSerializer.Serialize(new
        {
            data = new { id = 1, names = new[] { new { kind = "main", lang = "ja", text = "新标题" } } },
        }), TimeSpan.FromHours(2));
        var original = $"metadata:works:1,2,3:data:{Version2}";
        await cache.SetCacheAsync(original, JsonSerializer.Serialize(new { items = new[] { Work(1), Work(2), Work(3) } }),
            TimeSpan.FromDays(-1));

        using var handler = new StubHandler(_ => throw new HttpRequestException("offline"));
        using var client = Client(handler);
        var vm = Mine(Source(client, cache));
        await vm.LoadAsync();
        Assert.Equal(("GET", request), Assert.Single(handler.Requests));
        Assert.Equal(Enumerable.Range(1, size), vm.Entries.Select(e => e.Anime.ID).Order());
        Assert.Equal("新标题", vm.Entries.Single(e => e.Anime.ID == 1).Anime.Title);
        Assert.False(vm.IsError, vm.ErrorMessage);
        Assert.False(vm.HasPendingCards);
        Assert.Null(await cache.GetCacheAsync(original));
        Assert.Null(await cache.GetCacheAllowExpiredAsync("metadata:detail:2"));
        Assert.Null(await cache.GetCacheAllowExpiredAsync("metadata:works:2,3:last"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public async Task Mine_BrokenDetailRowsLeaveTheirSlotsForValidCardsFromTheSameVersion(int hours)
    {
        await TrackMineAsync([1, 2, 3]);
        var cache = new CacheService(DbFactory);
        await cache.SetCacheAsync(MetadataDataSource.VersionCacheKey, Version2, TimeSpan.FromDays(1));
        var ttl = TimeSpan.FromHours(hours);
        const string brokenName = """{"data":{"id":1,"names":[null]}}""";
        const string brokenRating = """{"data":{"id":2,"ratings":[null]}}""";
        await cache.SetCacheAsync("metadata:detail:1", brokenName, ttl);
        await cache.SetCacheAsync("metadata:detail:2", brokenRating, ttl);
        await cache.SetCacheAsync("metadata:detail:3", JsonSerializer.Serialize(new { data = Work(3) }), ttl);
        await cache.SetCacheAsync($"metadata:works:1,2,4:data:{Version2}",
            JsonSerializer.Serialize(new { items = new[] { Work(1), Work(2), Work(4) } }), ttl);
        using var handler = new StubHandler(_ => throw new HttpRequestException("offline"));
        using var client = Client(handler);
        var vm = Mine(Source(client, cache));
        await vm.LoadAsync();
        Assert.False(vm.IsError, vm.ErrorMessage);
        Assert.Equal(["作品1", "作品2", "作品3"], vm.Entries.Select(e => e.Anime.Title).Order());
        if (hours > 0) Assert.Empty(handler.Requests);
        else Assert.Equal(("GET", "/v1/works?ids=1,2,3"), Assert.Single(handler.Requests));
        Assert.Equal(brokenName, await cache.GetCacheAllowExpiredAsync("metadata:detail:1"));
        Assert.Equal(brokenRating, await cache.GetCacheAllowExpiredAsync("metadata:detail:2"));
    }

    [Fact]
    public async Task Mine_OneRetainedDetailUsesOnlyTheCardFieldsWhenOffline()
    {
        await TrackMineAsync([1]);
        var cache = new CacheService(DbFactory);
        const string detail = """
            {"data":{"id":1,"names":[{"kind":"main","lang":"zh-Hans","text":"旧标题"}],
                "staff":[null],"characters":[null]}}
            """;
        await cache.SetCacheAsync("metadata:detail:1", detail, TimeSpan.FromDays(-1));
        using var handler = new StubHandler(_ => throw new HttpRequestException("offline"));
        using var client = Client(handler);
        var vm = Mine(Source(client, cache));
        await vm.LoadAsync();
        Assert.Equal(("GET", "/v1/works/1"), Assert.Single(handler.Requests));
        var anime = Assert.Single(vm.Entries).Anime;
        Assert.Equal("旧标题", anime.Title);
        Assert.EndsWith("/v1/images/work/1/cover?size=large", anime.CoverURL);
        Assert.False(vm.IsError, vm.ErrorMessage);
        Assert.Equal(detail, await cache.GetCacheAllowExpiredAsync("metadata:detail:1"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public async Task Mine_OneDamagedDetailDoesNotPreventTheNormalRequestOrOfflineFallback(int hours)
    {
        await TrackMineAsync([1, 2]);
        var cache = new CacheService(DbFactory);
        await cache.SetCacheAsync(MetadataDataSource.VersionCacheKey, Version2, TimeSpan.FromDays(1));
        const string broken = """{"data":{"id":1,"names":[null]}}""";
        await cache.SetCacheAsync("metadata:detail:1", broken, TimeSpan.FromHours(hours));
        await cache.SetCacheAsync("metadata:detail:2", JsonSerializer.Serialize(new { data = Work(2) }), TimeSpan.FromHours(1));
        await cache.SetCacheAsync($"metadata:works:1,3:data:{Version2}",
            JsonSerializer.Serialize(new { items = new[] { Work(1), Work(3) } }), TimeSpan.FromDays(-2));

        using var handler = new StubHandler(_ => throw new HttpRequestException("offline"));
        using var client = Client(handler);
        var vm = Mine(Source(client, cache));
        await vm.LoadAsync();
        Assert.Equal(("GET", "/v1/works/1"), Assert.Single(handler.Requests));
        Assert.Equal(["作品1", "作品2"], vm.Entries.Select(e => e.Anime.Title).Order());
        Assert.False(vm.IsError, vm.ErrorMessage);
        Assert.Equal(broken, await cache.GetCacheAllowExpiredAsync("metadata:detail:1"));
    }

    [Theory]
    [InlineData("1,2,3,4")]
    [InlineData("1,2,3,4,5")]
    public async Task Mine_InvalidRowsDoNotHideOtherCardsOrBlockOlderRetainedBatches(string query)
    {
        await TrackMineAsync([1, 2, 3, 4]);
        var cache = new CacheService(DbFactory);
        await cache.SetCacheAsync(MetadataDataSource.VersionCacheKey, Version2, TimeSpan.FromDays(1));
        var key = $"metadata:works:{query}:data:{Version2}";
        var mixed = JsonSerializer.Serialize(new
        {
            items = new object?[]
            {
                null, Work(1), new { id = 2, names = new object?[] { null } },
                new { id = 3, summaries = (object?)null }, new { id = 4, ratings = new object?[] { null } },
            },
        });
        await cache.SetCacheAsync(key, mixed, TimeSpan.FromHours(-1));
        await cache.SetCacheAsync($"metadata:works:2,3,4:data:{Version2}",
            JsonSerializer.Serialize(new { items = new[] { Work(2), Work(3), Work(4) } }), TimeSpan.FromDays(-2));

        using var handler = new StubHandler(_ => throw new HttpRequestException("offline"));
        using var client = Client(handler);
        var vm = Mine(Source(client, cache));
        await vm.LoadAsync();
        Assert.Equal(("GET", "/v1/works?ids=1,2,3,4"), Assert.Single(handler.Requests));
        Assert.Equal(["作品1", "作品2", "作品3", "作品4"], vm.Entries.Select(e => e.Anime.Title).Order());
        Assert.False(vm.IsError, vm.ErrorMessage);
        Assert.Equal(mixed, await cache.GetCacheAllowExpiredAsync(key));
    }

    [Fact]
    public async Task Mine_RetainedBatchesRequireTheSameVersionAndBothRequestedAndPublicIds()
    {
        await TrackMineAsync([1, 2, 3, 4, 5]);
        var cache = new CacheService(DbFactory);
        await cache.SetCacheAsync(MetadataDataSource.VersionCacheKey, Version2, TimeSpan.FromDays(1));
        await cache.SetCacheAsync($"metadata:works:1,7:data:{Version2}",
            JsonSerializer.Serialize(new { items = new[] { Work(1), Work(2), Work(7) } }), TimeSpan.FromDays(-29));
        await cache.SetCacheAsync($"metadata:works:3,7:data:{Version1}",
            JsonSerializer.Serialize(new { items = new[] { Work(3) } }), TimeSpan.FromDays(-1));
        await cache.SetCacheAsync($"metadata:works:4,7:data:{Version2}",
            JsonSerializer.Serialize(new { items = new[] { Work(4) } }), TimeSpan.FromDays(-31));
        await cache.SetCacheAsync($"metadata:works:5,7:data:{Version2}",
            JsonSerializer.Serialize(new { items = new[] { new { id = 5, status = "deactivated" } } }), TimeSpan.FromHours(-1));
        var broken = $"metadata:works:2,8:data:{Version2}";
        await cache.SetCacheAsync(broken, "bad-json", TimeSpan.FromHours(-2));

        using var handler = new StubHandler(_ => throw new HttpRequestException("offline"));
        using var client = Client(handler);
        var vm = Mine(Source(client, cache));
        await vm.LoadAsync();
        Assert.Equal(("GET", "/v1/works?ids=1,2,3,4,5"), Assert.Single(handler.Requests));
        Assert.Equal(1, Assert.Single(vm.Entries).Anime.ID);
        Assert.True(vm.IsError);
        Assert.Equal("bad-json", await cache.GetCacheAllowExpiredAsync(broken));
    }

    [Theory]
    [InlineData("deactivated")]
    [InlineData("not_found")]
    public async Task Mine_AConfirmedMissingDetailDoesNotReviveAnExpiredBatch(string code)
    {
        await TrackMineAsync([2]);
        var cache = new CacheService(DbFactory);
        await cache.SetCacheAsync(MetadataDataSource.VersionCacheKey, Version2, TimeSpan.FromDays(1));
        await cache.SetCacheAsync($"metadata:works:1,2:data:{Version2}",
            JsonSerializer.Serialize(new { items = new[] { Work(2) } }), TimeSpan.FromDays(-1));
        using var handler = new StubHandler(_ => Reply(new { code }, Version2, status: HttpStatusCode.NotFound));
        using var client = Client(handler);
        var vm = Mine(Source(client, cache));
        await vm.LoadAsync();
        Assert.Equal(("GET", "/v1/works/2"), Assert.Single(handler.Requests));
        Assert.Empty(vm.Entries);
    }

    [Fact]
    public async Task Mine_LaterBatchFailureRecoversUnsentCardsButNotAConfirmedMissingWork()
    {
        // 第二批离线，第三批还没发出。第一批明确缺失的那一部不能由旧卡片补回。
        var ids = Enumerable.Range(1, 203).ToArray();
        await TrackMineAsync(ids);
        var cache = new CacheService(DbFactory);
        await cache.SetCacheAsync(MetadataDataSource.VersionCacheKey, Version2, TimeSpan.FromDays(1));
        foreach (var old in ids.Chunk(51))
            await cache.SetCacheAsync($"metadata:works:{string.Join(',', old)}:data:{Version2}",
                JsonSerializer.Serialize(new { items = old.Select(id => Work(id)) }), TimeSpan.FromDays(-1));

        var missing = 0;
        using var handler = new StubHandler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath != "/v1/works")
                return Reply(new { code = "not_found" }, Version2, HttpStatusCode.NotFound);
            if (missing != 0) throw new HttpRequestException("offline");
            var first = Query(request, "ids").Split(',').Select(int.Parse).ToArray();
            missing = first[0];
            return Reply(new { items = first.Skip(1).Select(id => Work(id)) }, Version2);
        });
        using var client = Client(handler);
        var vm = Mine(Source(client, cache));
        await vm.LoadAsync();
        Assert.Contains($"/v1/works/{missing}", handler.GetPaths);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(ids.Except([missing]), vm.Entries.Select(e => e.Anime.ID).Order());
        Assert.False(vm.IsError, vm.ErrorMessage);
    }

    [Fact]
    public async Task Mine_InterruptedLoadKeepsCompletedBatchAndRetriesOnlyOutstandingCards()
    {
        var ids = Enumerable.Range(1, 105).ToArray();
        await TrackMineAsync(ids);
        var batches = new List<int[]>();
        using var handler = new StubHandler(request =>
        {
            batches.Add(Query(request, "ids").Split(',').Select(int.Parse).ToArray());
            if (batches.Count == 2) throw new HttpRequestException("offline");
            return Cards(request);
        });
        using var client = Client(handler);
        var vm = Mine(Source(client));

        await vm.LoadAsync();

        Assert.True(vm.IsError);
        Assert.False(vm.HasPendingCards);
        Assert.Equal(2, batches.Count);
        Assert.Equal(100, batches[0].Length);
        Assert.Equal(batches[0].Order(), vm.Entries.Select(entry => entry.Anime.ID).Order());

        await vm.LoadAsync();

        Assert.False(vm.IsError, vm.ErrorMessage);
        Assert.Equal(3, batches.Count);
        Assert.Equal(batches[1], batches[2]);
        Assert.Equal(ids, vm.Entries.Select(entry => entry.Anime.ID).Order());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task Mine_UnavailableCardsDoNotSuggestTheTrackingGroupIsEmpty(int count)
    {
        await TrackMineAsync(Enumerable.Range(1, count));
        var offline = true;
        using var handler = new StubHandler(request => offline ? throw new HttpRequestException("offline") : Cards(request));
        using var client = Client(handler);
        var vm = Mine(Source(client));
        await vm.LoadAsync();

        Assert.True(vm.HasNoEntries);
        Assert.False(vm.HasPendingCards);
        Assert.Equal(count, vm.SelectedSection.Count);
        Assert.Contains($"{count} 部", vm.EmptyText);
        Assert.Contains("标记已保留", vm.EmptyText);
        Assert.NotEqual(vm.SelectedSection.EmptyMessage, vm.EmptyText);

        var marked = vm.SelectedSection;
        await vm.SelectSectionAsync(vm.StatusSections.Single(s => s.Status == AnimeTrackingStatus.Completed));
        Assert.True(vm.HasNoEntries);
        Assert.Equal(vm.SelectedSection.EmptyMessage, vm.EmptyText);

        offline = false;
        await vm.SelectSectionAsync(marked);
        Assert.Equal(count, vm.Entries.Count);
        Assert.False(vm.IsError);
        Assert.False(vm.HasNoEntries);
        await vm.SearchAsync("没有这个标题");
        Assert.True(vm.HasNoEntries);
        Assert.Equal("没有匹配的作品", vm.EmptyText);
    }

    private static HttpResponseMessage Cards(HttpRequestMessage request)
    {
        object Card(int id) => id == 1
            ? Work(id, "2026", [new("bangumi", 8.2, 1)])
            : Work(id);
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/v1/works")
            return Reply(new { items = Query(request, "ids").Split(',').Select(int.Parse).Reverse().Select(Card).ToArray() });
        return Reply(new { data = Card(int.Parse(path.Split('/').Last())) });
    }

    private async Task TrackMineAsync(IEnumerable<int> ids)
    {
        await RunProductionMigrationAsync();
        var tracking = new TrackingService(DbFactory);
        foreach (var id in ids) await tracking.SetStatusAsync(id, AnimeTrackingStatus.Watching);
    }

    private ManagementViewModel Mine(MetadataDataSource remote)
    {
        var source = new PersonalAnimeDataSource(remote, DbFactory);
        var tracking = new TrackingService(DbFactory);
        return new ManagementViewModel(tracking, source, new SavedTagService(DbFactory),
            new LocalSearchService(tracking, source, NullLogger<LocalSearchService>.Instance),
            new ArchiveService(DbFactory), NullLogger.Instance);
    }
}
