using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace AniMeido.Tests;

public sealed partial class MetadataDataSourceTests
{
    [Fact]
    public async Task ParticipantSearchUsesOnlyNamesAndKeepsTheMatchedAliasAcrossPages()
    {
        await CreateBaseTablesAsync();
        using var handler = new StubHandler(r =>
        {
            Assert.Equal("/v1/search", r.RequestUri!.AbsolutePath);
            Assert.Equal("participant", Query(r, "type"));
            Assert.Equal("20", Query(r, "limit"));
            if (Query(r, "q") == "无结果") return Reply(new { total = 0, items = Array.Empty<object>() });
            Assert.Equal("花 & 菜", Query(r, "q"));
            var first = Query(r, "offset") == "0";
            if (!first) Assert.Equal("1", Query(r, "offset"));
            return Reply(new { total = 2, items = new[] { new { id = first ? 7 : 8,
                mainNames = new Dictionary<string,string> { ["zh-Hans"] = "花泽香菜", ["ja"] = "花澤香菜" },
                matchedName = first ? "花澤香菜" : "花泽香菜" } } });
        });
        using var client = Client(handler);
        var vm = new ParticipantSearchViewModel(new PersonalAnimeDataSource(Source(client), DbFactory), NullLogger.Instance);
        await vm.SearchAsync(" 花 & 菜 ");
        var row = Assert.Single(vm.Items);
        Assert.Equal((7, "花泽香菜", "花澤香菜"), (row.Id, row.Name, row.Alias));
        Assert.Equal(Image("participant/7/avatar", "small"), row.AvatarUrl);
        Assert.True(vm.CanLoadMore);
        await vm.LoadMoreAsync();
        Assert.Equal(new[] { 7, 8 }, vm.Items.Select(i => i.Id));
        Assert.False(vm.Items[1].HasAlias);
        Assert.False(vm.CanLoadMore);
        await vm.SearchAsync("无结果");
        Assert.Empty(vm.Items);
        Assert.Contains("未找到", vm.Status);
    }

    [Fact]
    public async Task ParticipantSearchDoesNotAppendAnotherDataVersion()
    {
        await CreateBaseTablesAsync();
        using var handler = new StubHandler(r =>
        {
            var first = Query(r, "offset") == "0";
            return Reply(new { total = 2, items = new[] { new { id = first ? 10 : 20, matchedName = "测试" } } },
                first ? Version1 : "20261125.2");
        });
        using var client = Client(handler);
        var vm = new ParticipantSearchViewModel(Source(client), NullLogger.Instance);
        await vm.SearchAsync("测试");
        await vm.LoadMoreAsync();
        Assert.Equal(10, Assert.Single(vm.Items).Id);
        Assert.Contains("重新搜索", vm.Status);
        Assert.False(vm.CanLoadMore);
    }

    [Fact]
    public async Task ParticipantSearchClearingWhileWaitingDoesNotPublishTheOldReply()
    {
        await CreateBaseTablesAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new StubHandler(async (r, token) =>
        {
            started.TrySetResult();
            await release.Task;
            return Reply(new { total = 1, items = new[] { new { id = 1, matchedName = "旧" } } });
        });
        using var client = Client(handler);
        var vm = new ParticipantSearchViewModel(Source(client), NullLogger.Instance);
        var old = vm.SearchAsync("旧");
        try { await started.Task.WaitAsync(TimeSpan.FromSeconds(5)); vm.Clear(); }
        finally { release.TrySetResult(); }
        await old;
        Assert.Empty(vm.Items);
        Assert.Equal("", vm.Status);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task ParticipantSearchAlbumFailureKeepsWorksAndRetriesOnlyAlbums()
    {
        await RunProductionMigrationAsync();
        bool broken = true;
        int workRequests = 0;
        using var handler = new StubHandler(r =>
        {
            if (r.RequestUri!.AbsolutePath == "/v1/vocab") return Vocab(r);
            if (r.RequestUri.AbsolutePath.EndsWith("/albums", StringComparison.Ordinal))
                return broken ? Raw("{") : Reply(new { total = 0, items = Array.Empty<object>() });
            Assert.Equal("/v1/participants/7/works", r.RequestUri.AbsolutePath);
            Interlocked.Increment(ref workRequests);
            var staff = Query(r, "relation") == "staff";
            return Reply(new { total = staff ? 1 : 0, items = staff
                ? new object[] { new { work = Brief(1,"2026-04-01",7,300), role = "director" } }
                : Array.Empty<object>() });
        });
        using var client = Client(handler);
        var vm = new PersonSearchResultsViewModel(new PersonalAnimeDataSource(Source(client), DbFactory),
            new TrackingService(DbFactory), NullLogger.Instance);
        await vm.LoadAsync(7, "制作人", allCredits: true);
        Assert.True(vm.AlbumLoadFailed);
        Assert.Equal(1, Assert.Single(vm.Results).ID);
        var seen = workRequests;
        broken = false;
        await vm.LoadAlbumsAsync();
        Assert.False(vm.AlbumLoadFailed);
        Assert.Empty(vm.Albums);
        Assert.Equal(seen, workRequests);
        Assert.Equal(1, Assert.Single(vm.Results).ID);
    }

    [Fact]
    public async Task ParticipantSearchOpensStaffAndVoiceCreditsWithoutRepeatingSharedWorks()
    {
        using var handler = new StubHandler(r =>
        {
            if (r.RequestUri!.AbsolutePath == "/v1/vocab") return Vocab(r);
            if (r.RequestUri.AbsolutePath == "/v1/participants/7/albums")
                return Reply(new { total = 1, items = new[] { new { id = 9, title = "合成专辑", releaseDate = "2020", roles = new[] { "作曲", "编曲" } } } });
            Assert.Equal("/v1/participants/7/works", r.RequestUri.AbsolutePath);
            var staff = Query(r, "relation") == "staff";
            if (!staff) Assert.Equal("cv", Query(r, "relation"));
            return Reply(new { total = staff ? 2 : 1, items = staff
                ? new object[] { new { work = Brief(1,"2026-04-01",7,300), role = "director" }, new { work = Brief(2,"2026-01-01",7,300), role = "director" } }
                : new object[] { new { work = Brief(1,"2026-04-01",7,300), character = new { id = 9, mainNames = new { ja = "人" } } } } });
        });
        using var client = Client(handler);
        await RunProductionMigrationAsync();
        var vm = new PersonSearchResultsViewModel(new PersonalAnimeDataSource(Source(client), DbFactory),
            new TrackingService(DbFactory), NullLogger.Instance);
        await vm.LoadAsync(7, "制作人", allCredits: true);
        Assert.Equal("作曲、编曲", Assert.Single(vm.Albums).RoleText);
        Assert.Equal("参与作品：制作人", vm.Title);
        Assert.Equal(new[] { 1, 2 }, vm.Results.Select(w => w.ID));
        var rows = vm.DesktopWorkSnapshots;
        Assert.Equal(new[] { 1, 2 }, rows.Select(w => w.ID));
        Assert.Equal("配音、导演", rows[0].Staff);
        Assert.Equal("导演", rows[1].Staff);
    }
}
