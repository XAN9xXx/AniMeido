using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using Microsoft.Extensions.DependencyInjection;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Exceptions;
using AniMeido.Plugin.Base.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;

namespace AniMeido.Tests;

public sealed partial class MetadataDataSourceTests
{
    [Fact]
    public async Task CompleteSearchKeepsRawRatingsAndRecalculatesAcrossShanghaiMidnightOffline()
    {
        await CreateBaseTablesAsync();
        var clock = new TestTime { Now = new(2026, 10, 19, 15, 59, 0, TimeSpan.Zero) };
        var online = true;
        using var handler = new StubHandler(request =>
        {
            if (!online) throw new HttpRequestException("offline");
            if (request.RequestUri!.AbsolutePath == "/v1/version")
                return SearchCapabilities();
            Assert.Equal("/v1/search/brief", request.RequestUri.AbsolutePath);
            return Reply(new { searchVersion = "lucene-1", asOf = "2026-10-19", complete = true, total = 2, items = new[]
            {
                new { id = 1, mainNames = new { ja = "原名" }, matchedName = "别名", matchedNameKind = "alias", relevanceOrder = 0,
                    firstDate = "2020", format = "tv", ratings = new[] { new MetadataRating("anilist", 90, 1000, "2026-10-04"), new MetadataRating("bangumi", 6, 100) } },
                new { id = 2, mainNames = new { ja = "第二部" }, matchedName = "第二部", matchedNameKind = "main", relevanceOrder = 1,
                    firstDate = "2020", format = "tv", ratings = new[] { new MetadataRating("bangumi", 8, 500) } }
            } });
        });
        using var client = Client(handler);
        IKeywordSearchSource source = Source(client, time: clock);
        var request = new KeywordSearchRequest("query", Complete: true);
        var first = await source.SearchPageAsync(request, default);
        Assert.NotNull(first.Items[0].Score);
        Assert.Equal("别名", first.MatchedNames.First().Name);
        Assert.Equal(new DateOnly(2020, 1, 1), first.Items[0].AirDate);
        clock.Now += TimeSpan.FromMinutes(2); online = false;
        var next = await source.SearchPageAsync(request, default);
        Assert.NotNull(next.Cursor.OfflineAt);
        Assert.Null(next.Items[0].Score);
        var low = await source.SearchPageAsync(request with { IncludeLowVotes = true }, default);
        Assert.Equal(6, low.Items[0].Score);
        Assert.Equal(new[] { 1, 2 }, low.MatchedNames.Select(i => i.Id));
    }

    [Theory]
    [InlineData("search_context_changed", HttpStatusCode.Conflict)]
    [InlineData("full_sort_unavailable", HttpStatusCode.UnprocessableEntity)]
    public async Task SearchContractErrorsDoNotFallBackToOldCompleteResults(string code, HttpStatusCode status)
    {
        await CreateBaseTablesAsync();
        var clock = new TestTime { Now = new(2026, 10, 19, 15, 59, 0, TimeSpan.Zero) };
        var rejected = false;
        using var handler = new StubHandler(r =>
        {
            if (r.RequestUri!.AbsolutePath == "/v1/version") return SearchCapabilities();
            Assert.Equal("/v1/search/brief", r.RequestUri.AbsolutePath);
            return rejected ? Reply(new { code }, status: status) : CompleteMatch();
        });
        using var client = Client(handler);
        IKeywordSearchSource source = Source(client, time: clock);
        var request = new KeywordSearchRequest("q", Complete: true);
        Assert.Equal(7, Assert.Single((await source.SearchPageAsync(request, default)).Items).ID);

        // 跨过上海午夜，让今日缓存未命中，但保留昨日可用的 :last。
        clock.Now += TimeSpan.FromMinutes(2);
        rejected = true;
        var error = await Assert.ThrowsAsync<MetadataServiceException>(() => source.SearchPageAsync(request, default));
        Assert.Equal(code, error.Code);
        Assert.Equal(2, handler.GetPaths.Count(path => path.StartsWith("/v1/search/brief?", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task SearchCacheHonorsExpectedContextAndNeverMasksForceRefreshFailures()
    {
        await CreateBaseTablesAsync();
        var clock = new TestTime { Now = new(2026, 10, 19, 15, 59, 0, TimeSpan.Zero) };
        var online = true;
        using var handler = new StubHandler(r =>
        {
            if (r.RequestUri!.AbsolutePath == "/v1/version") return SearchCapabilities();
            Assert.Equal("/v1/search/brief", r.RequestUri.AbsolutePath);
            return online ? CompleteMatch() : throw new HttpRequestException("offline");
        });
        using var client = Client(handler);
        IKeywordSearchSource source = Source(client, time: clock);
        var request = new KeywordSearchRequest("a&中文", Complete: true, Format: AnimeMediaFormat.Ona);
        var initial = await source.SearchPageAsync(request, default);
        var context = Assert.IsType<SearchContext>(initial.Cursor.Context);
        Assert.Equal(new SearchContext(Version1, "lucene-1", "2026-10-19"), context);
        request = request with { Expected = context };

        online = false;
        var hit = await source.SearchPageAsync(request, default);
        Assert.Null(hit.Cursor.OfflineAt);
        Assert.Equal(7, Assert.Single(hit.Items).ID);
        // 强制刷新直接传播请求错误；普通读取找不到同一上下文的旧页时包装为搜索失败。
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            source.SearchPageAsync(request with { ForceRefresh = true }, default));
        await Assert.ThrowsAsync<MetadataServiceException>(() =>
            source.SearchPageAsync(request with { Expected = context with { SearchVersion = "lucene-2" } }, default));

        clock.Now += TimeSpan.FromMinutes(2);
        var stale = await source.SearchPageAsync(request, default);
        Assert.Equal(initial.Cursor.Context, stale.Cursor.Context);
        Assert.Equal(clock.Now - TimeSpan.FromMinutes(2), stale.Cursor.OfflineAt);
        Assert.Equal(7, Assert.Single(stale.Items).ID);
        var requests = handler.GetPaths.Where(path => path.StartsWith("/v1/search/brief?", StringComparison.Ordinal)).ToArray();
        Assert.Equal(4, requests.Length);
        Assert.All(requests, path =>
        {
            Assert.Contains("q=" + Uri.EscapeDataString("a&中文"), path);
            Assert.Contains("&format=web", path);
            Assert.DoesNotContain("&offset=", path);
            Assert.DoesNotContain("&limit=", path);
        });
        Assert.DoesNotContain("&expected", requests[0]);
        Assert.Contains("&expectedSearchVersion=lucene-2", requests[2]);
        Assert.Contains("&expectedDataVersion=" + Version1, requests[3]);
        Assert.Contains("&expectedAsOf=2026-10-19", requests[3]);
    }

    [Theory]
    [InlineData(false, 2, 8)]
    [InlineData(true, 3, 8)]
    [InlineData(true, 2, 7)]
    public async Task IncompleteSearchDoesNotSeedTheNextLookup(bool complete, int total, int secondId)
    {
        await CreateBaseTablesAsync();
        var valid = false;
        using var handler = new StubHandler(r => r.RequestUri!.AbsolutePath == "/v1/version"
            ? SearchCapabilities()
            : valid ? CompleteMatch()
            : Reply(new { searchVersion = "lucene-1", asOf = "2026-10-19", complete, total,
                items = new[] { new { id = 7 }, new { id = secondId } } }));
        using var client = Client(handler);
        IKeywordSearchSource source = Source(client);
        var request = new KeywordSearchRequest("q", Complete: true);
        await Assert.ThrowsAsync<MetadataServiceException>(() => source.SearchPageAsync(request, default));

        valid = true;
        var result = await source.SearchPageAsync(request, default);
        Assert.Equal(7, Assert.Single(result.Items).ID);
        Assert.Equal(2, handler.GetPaths.Count(path => path.StartsWith("/v1/search/brief?", StringComparison.Ordinal)));
    }

    private static HttpResponseMessage SearchCapabilities()
        => Reply(new { data = new { search = new { searchVersion = "lucene-1", completeWorkSort = true } } });

    private static HttpResponseMessage CompleteMatch()
        => Reply(new { searchVersion = "lucene-1", asOf = "2026-10-19", complete = true, total = 1,
            items = new[] { new { id = 7, mainNames = new { ja = "匹配" } } } });

    [Fact]
    public async Task RegisteredSearchUsesOneSourceForPublicResultsParticipantsAndLocalOnlyTitles()
    {
        await RunProductionMigrationAsync();
        using (var connection = await DbFactory.OpenAsync())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                INSERT INTO legacy_anime_refs(LocalId, LegacyBangumiId, Reason, TitleSnapshot, RecordedAt)
                VALUES(-7, 7, 'not_found', '记忆中的作品', '2026-11-01');
                """;
            await command.ExecuteNonQueryAsync();
        }

        using var handler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/v1/version" => Reply(new { data = new { apiVersion = "v1" } }),
            "/v1/search" when Query(request, "type") == "participant" => Reply(new
            {
                total = 1, items = new[] { new { id = 11, mainNames = new { ja = "制作人" }, matchedName = "别名" } },
            }),
            "/v1/search" => Reply(new { total = 1, items = new[] { new { id = 5, matchedName = "作品" } } }),
            "/v1/works" => Reply(new { total = 1, items = new[] { Work(5) } }),
            _ => throw new InvalidOperationException($"意外的资料请求：{request.RequestUri}"),
        });
        await using var provider = SearchProvider(handler);
        await provider.GetRequiredService<TrackingService>().SetStatusAsync(-7, AnimeTrackingStatus.Watching);
        var works = RegisteredWorkSearch(provider);
        var people = new ParticipantSearchViewModel(provider.GetRequiredService<IAnimeDataSource>(), NullLogger.Instance);

        await works.SearchAsync("作品");
        await people.SearchAsync("别名");

        var local = Assert.Single(works.LocalMatches).Anime;
        Assert.Equal((-7, "记忆中的作品"), (local.ID, local.Title));
        Assert.Equal(5, Assert.Single(works.Results).Anime.ID);
        var person = Assert.Single(people.Items);
        Assert.Equal((11, "制作人", "别名"), (person.Id, person.Name, person.Alias));
        Assert.DoesNotContain(handler.GetPaths, path => path.Contains("-7", StringComparison.Ordinal));
    }

    [Fact]
    public async Task KeywordScoreSortUsesWholeSetAndRetainsLocalMatches()
    {
        await RunProductionMigrationAsync();
        using var handler = new StubHandler(r =>
        {
            if (r.RequestUri!.AbsolutePath == "/v1/version") return SearchCapabilities();
            if (r.RequestUri.AbsolutePath == "/v1/works/33") return Reply(new { data = Work(33) });
            if (r.RequestUri.AbsolutePath == "/v1/search")
                return Reply(new { searchVersion = "lucene-1", asOf = "2026-10-19", total = 25, items = Enumerable.Range(1, 20).Select(id => new { id, matchedName = "命中" + id }) });
            if (r.RequestUri.AbsolutePath == "/v1/search/brief")
                return Reply(new { searchVersion = "lucene-1", asOf = "2026-10-19", complete = true, total = 25,
                    items = Enumerable.Range(1, 25).Select(id => new { id, mainNames = new { ja = "作品" + id }, matchedName = "命中" + id,
                        relevanceOrder = id - 1, firstDate = "2020-01-01", format = "tv", ratings = new[] { new MetadataRating("bangumi", id / 3.0, id == 24 ? 100 : 500) } }) });
            return Reply(new { total = 20, items = Enumerable.Range(1, 20).Select(id => Work(id)) });
        });
        using var client = Client(handler);
        // 让检索缓存使用与合成响应 asOf 相同的业务日。
        var source = new PersonalAnimeDataSource(Source(client), DbFactory);
        var tracking = new TrackingService(DbFactory);
        await tracking.SetStatusAsync(33, AnimeTrackingStatus.Watching);
        var model = new GlobalSearchViewModel(source, tracking, FeatureState,
            new LocalSearchService(tracking, source, NullLogger<LocalSearchService>.Instance),
            new SavedTagService(DbFactory), NullLogger.Instance);
        await model.SearchAsync("作品");
        var local = Assert.Single(model.LocalMatches);
        Assert.Equal(33, local.Anime.ID);
        Assert.Equal(1, model.Results[0].Anime.ID);
        await model.SetSortAsync(SearchSortKey.Score);
        Assert.Equal(25, model.Results[0].Anime.ID);
        Assert.DoesNotContain(model.Results, i => i.Anime.ID == 24);
        await model.SetIncludeLowVotesAsync(true);
        Assert.Equal(24, model.Results[1].Anime.ID);
        Assert.Equal("命中24", model.Results[1].MatchedName);
        Assert.Single(handler.GetPaths, p => p.StartsWith("/v1/search/brief", StringComparison.Ordinal));
        await model.LoadMoreAsync();
        Assert.Equal(25, model.Results.Count);
        Assert.False(model.CanLoadMore);
        model.CancelPendingSearch();
        await model.ResumePendingSearchAsync();
        Assert.Equal(25, model.Results.Count);
        Assert.Equal(SearchSortKey.Score, model.SortKey);
        Assert.True(model.IncludeLowVotes);
        Assert.Same(local, Assert.Single(model.LocalMatches));
        await model.SelectFormatAsync(AnimeMediaFormat.Television);
        Assert.False(model.IsError);
        Assert.Equal(25, model.Results[0].Anime.ID);
        Assert.Contains(handler.GetPaths, path => path.StartsWith("/v1/search/brief?", StringComparison.Ordinal)
            && path.Contains("format=tv", StringComparison.Ordinal));
        Assert.Single(handler.GetPaths, path => path == "/v1/works/33");
    }

    [Fact]
    public void DateSortKeepsUnknownLastAndEqualDateIdsAscendingInBothDirections()
    {
        List<Anime> items = [new(3, "三", null, [], new(2020, 1, 1), null, "", 2020, 1),
            new(1, "一", null, [], new(2020, 1, 1), null, "", 2020, 1), new(2, "二", null, [], null, null, "", 0, 0)];
        Assert.Equal(new[] { 1, 3, 2 }, TagSearchResults.Sort(items, "date", true).Select(a => a.ID));
        Assert.Equal(new[] { 1, 3, 2 }, TagSearchResults.Sort(items, "date", false).Select(a => a.ID));
    }

    [Fact]
    public async Task OlderServerReceivesOnlySupportedPagingParameters()
    {
        await CreateBaseTablesAsync();
        using var handler = new StubHandler(r =>
        {
            if (r.RequestUri!.AbsolutePath == "/v1/version") return Reply(new { data = new { apiVersion = "v1" } });
            if (r.RequestUri.AbsolutePath == "/v1/search")
            {
                Assert.DoesNotContain("expected", r.RequestUri.Query);
                Assert.DoesNotContain("format=", r.RequestUri.Query);
                var id = Query(r, "offset") == "0" ? 1 : 2;
                return Reply(new { total = 2, items = new[] { new { id } } });
            }
            return Reply(new { total = 2, items = new[] { Work(1), Work(2) } });
        });
        using var client = Client(handler);
        IKeywordSearchSource source = Source(client);
        var first = await source.SearchPageAsync(new("query"), default);
        Assert.Equal(1, first.Cursor.NextOffset);
        var second = await source.SearchPageAsync(new("query", first.Cursor.NextOffset, Expected: first.Cursor.Context), default);
        Assert.Equal(2, Assert.Single(second.Items).ID);
        var error = await Assert.ThrowsAsync<MetadataServiceException>(() =>
            source.SearchPageAsync(new("query", Format: AnimeMediaFormat.Movie), default));
        Assert.Equal("full_sort_unavailable", error.Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OlderCompleteSortSuccessOrFailureCannotReplaceANewKeyword(bool fail)
    {
        await RunProductionMigrationAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new StubHandler(async (r, _) =>
        {
            if (r.RequestUri!.AbsolutePath == "/v1/version") return SearchCapabilities();
            if (r.RequestUri.AbsolutePath == "/v1/search/brief") { entered.TrySetResult(); return await finish.Task; }
            if (r.RequestUri.AbsolutePath == "/v1/search") return Reply(new { searchVersion = "lucene-1", asOf = "2026-10-19", total = 1,
                items = new[] { new { id = Query(r, "q") == "old" ? 1 : 2 } } });
            return Reply(new { total = 2, items = new[] { Work(1), Work(2) } });
        });
        using var client = Client(handler);
        var vm = CreateFinalBoundarySearch(Source(client), new RecordingLogger());
        await vm.SearchAsync("old");
        var pending = vm.SetSortAsync(SearchSortKey.Score);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await vm.SearchAsync("new");
            if (fail) finish.TrySetException(new HttpRequestException("late failure"));
            else finish.TrySetResult(Reply(new { complete = true, total = 0, items = Array.Empty<object>() }));
            await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(2, Assert.Single(vm.Results).Anime.ID);
            Assert.Equal(SearchSortKey.Match, vm.SortKey); Assert.False(vm.IsError);
        }
        finally { finish.TrySetCanceled(); await pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SearchRuleChangeRestartsOnceAndKeepsOldViewIfItChangesAgain(bool changesAgain)
    {
        await RunProductionMigrationAsync();
        var firstPageCalls = 0;
        using var handler = new StubHandler(r =>
        {
            if (r.RequestUri!.AbsolutePath == "/v1/version") return SearchCapabilities();
            if (r.RequestUri.AbsolutePath == "/v1/search")
            {
                if (Query(r, "offset") != "0") return Reply(new { code = "search_context_changed" }, status: HttpStatusCode.Conflict);
                var next = ++firstPageCalls > 1;
                if (next && changesAgain) return Reply(new { code = "search_context_changed" }, status: HttpStatusCode.Conflict);
                return Reply(new { searchVersion = next ? "lucene-2" : "lucene-1", asOf = "2026-10-19", total = next ? 1 : 2,
                    items = new[] { new { id = next ? 2 : 1 } } });
            }
            return Reply(new { total = 2, items = new[] { Work(1), Work(2) } });
        });
        await using var provider = SearchProvider(handler);
        var vm = RegisteredWorkSearch(provider);
        await vm.SearchAsync("query");
        await vm.LoadMoreAsync();
        Assert.Equal(2, firstPageCalls);
        Assert.Equal(changesAgain ? 1 : 2, Assert.Single(vm.Results).Anime.ID);
        Assert.Equal(changesAgain, vm.CanLoadMore);
        Assert.Equal(changesAgain, vm.IsError);
    }

    [Fact]
    public async Task KeywordPagingUsesRawHitsAndKeepsNamesWhenSomeWorksAreUnavailable()
    {
        await RunProductionMigrationAsync();
        var offsets = new List<int>();
        using var handler = new StubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/v1/version")
                return Reply(new { data = new { search = new { searchVersion = "one", completeWorkSort = true } } });
            if (request.RequestUri.AbsolutePath == "/v1/search")
            {
                var offset = int.Parse(Query(request, "offset"));
                offsets.Add(offset);
                if (offset != 0) Assert.Equal("one", Query(request, "expectedSearchVersion"));
                var ids = offset == 0 ? new[] { 1, 2 } : [3];
                return Reply(new { searchVersion = "one", asOf = "2026-10-19", total = 3,
                    items = ids.Select(id => new { id, matchedName = $"别名{id}" }) });
            }
            Assert.Equal("/v1/works", request.RequestUri.AbsolutePath);
            return Reply(new { items = new object[] { Work(1), new { id = 2, status = "deactivated" }, Work(3) } });
        });
        await using var provider = SearchProvider(handler);
        var vm = RegisteredWorkSearch(provider);
        await vm.SearchAsync("别名");
        Assert.Equal(1, Assert.Single(vm.Results).Anime.ID);
        Assert.True(vm.CanLoadMore);
        await vm.LoadMoreAsync();

        Assert.False(vm.IsError, vm.ErrorMessage);
        Assert.Equal([0, 2], offsets);
        Assert.Equal(["别名1", "别名3"], vm.Results.Select(item => item.MatchedName));
        Assert.False(vm.CanLoadMore);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InitialSearchAndFormatChangeRetryOnceWhenDetailsSwitchVersion(bool changeFormat)
    {
        await RunProductionMigrationAsync();
        var trigger = !changeFormat;
        var searchCalls = 0;
        var headerVersion = Version1;
        using var handler = new StubHandler(r =>
        {
            if (r.RequestUri!.AbsolutePath == "/v1/version") return Reply(new { data = new { search = new { searchVersion = "lucene-1", completeWorkSort = true } } }, headerVersion);
            if (r.RequestUri.AbsolutePath == "/v1/search")
            {
                searchCalls++;
                var version = headerVersion;
                var id = trigger && changeFormat ? 3 : version == Version1 ? 1 : 2;
                if (trigger) { trigger = false; headerVersion = Version2; }
                return Reply(new { searchVersion = "lucene-1", asOf = "2026-10-19", total = 1,
                    items = new[] { new { id } } }, version);
            }
            return Reply(new { total = 3, items = new[] { Work(1), Work(2), Work(3) } }, headerVersion);
        });
        using var client = Client(handler);
        var vm = CreateFinalBoundarySearch(Source(client), new RecordingLogger());
        await vm.SearchAsync("query");
        if (changeFormat)
        {
            trigger = true;
            // 新查询取不同 ID，避免已缓存的详情遮住本次版本切换。
            await vm.SelectFormatAsync(AnimeMediaFormat.Television);
        }
        Assert.False(vm.IsError);
        Assert.Equal(changeFormat ? 3 : 2, searchCalls);
        Assert.Equal(2, Assert.Single(vm.Results).Anime.ID);
    }

    [Fact]
    public async Task FailedLowVoteToggleKeepsBothPreviousOptionAndPreviousResults()
    {
        await RunProductionMigrationAsync();
        var reject = false;
        var clock = new TestTime();
        using var handler = new StubHandler(r =>
        {
            if (r.RequestUri!.AbsolutePath == "/v1/version") return SearchCapabilities();
            if (r.RequestUri.AbsolutePath == "/v1/search") return Reply(new { searchVersion = "lucene-1", asOf = "2026-10-19", total = 1, items = new[] { new { id = 1 } } });
            if (r.RequestUri.AbsolutePath == "/v1/search/brief")
                return reject ? Reply(new { code = "full_sort_unavailable" }, status: HttpStatusCode.UnprocessableEntity)
                    : Reply(new { searchVersion = "lucene-1", asOf = "2026-10-19", complete = true, total = 1, items = new[]
                    { new { id = 1, mainNames = new { ja = "低票作品" }, firstDate = "2020", format = "tv", ratings = new[] { new MetadataRating("bangumi", 8, 100) } } } });
            return Reply(new { total = 1, items = new[] { Work(1) } });
        });
        using var client = Client(handler);
        var vm = CreateFinalBoundarySearch(Source(client, time: clock), new RecordingLogger());
        await vm.SearchAsync("query");
        await vm.SetSortAsync(SearchSortKey.Score);
        await vm.SetIncludeLowVotesAsync(true);
        Assert.Equal(8, Assert.Single(vm.Results).Anime.Score);
        clock.Now += TimeSpan.FromDays(1);
        reject = true;
        await vm.SetIncludeLowVotesAsync(false);
        Assert.True(vm.IsError);
        Assert.True(vm.IncludeLowVotes);
        Assert.Equal(8, Assert.Single(vm.Results).Anime.Score);
    }
}
