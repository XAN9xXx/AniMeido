using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Exceptions;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;

namespace AniMeido.Tests;

public sealed class KeywordSearchPagesTests
{
    [Fact]
    public async Task OnlyAcceptedPagesChangeTheCursorAndRestartReplacesTheOldAliases()
    {
        var source = new SearchSource();
        var pages = new KeywordSearchPages(source);
        Assert.True(pages.SupportsPresentationRequests);

        var first = await pages.ReadAsync("原名", AnimeMediaFormat.Ova, true, default);
        Assert.False(pages.HasNextPage);
        Assert.Null(pages.MatchedName(1));
        pages.Accept(first);
        Assert.True(pages.HasNextPage);
        Assert.Equal("旧别名", pages.MatchedName(1));

        var restarted = await pages.ReadAsync("原名", AnimeMediaFormat.Ova, true, default, append: true);
        Assert.Equal(1, Assert.Single(pages.Items).ID);
        Assert.Equal(3, source.Requests.Count);
        var original = new KeywordSearchRequest("原名", Format: AnimeMediaFormat.Ova, IncludeLowVotes: true);
        Assert.Equal(original, source.Requests[0]);
        Assert.Equal(original with { Offset = 5, Expected = SearchSource.Context }, source.Requests[1]);
        Assert.Equal(original with { ForceRefresh = true }, source.Requests[2]);

        pages.Accept(restarted);
        Assert.False(pages.HasNextPage);
        Assert.Equal(2, Assert.Single(pages.Items).ID);
        Assert.Null(pages.MatchedName(1));
        Assert.Equal("新别名", pages.MatchedName(2));
        Assert.Equal(0, source.UnexpectedCalls);
    }

    private sealed class SearchSource : StrictAnimeDataSource, IKeywordSearchSource
    {
        internal static readonly SearchContext Context = new("数据甲", "规则甲", "2026-11-01");
        internal List<KeywordSearchRequest> Requests { get; } = [];

        public Task<KeywordSearchPage> SearchPageAsync(KeywordSearchRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            if (request.Offset != 0)
                throw MetadataServiceException.SearchFailure("search_context_changed", "索引已更新");

            var id = request.ForceRefresh ? 2 : 1;
            var work = new Anime(id, "作品", null, [], null, null, "", 2026, 10, null);
            var cursor = request.ForceRefresh ? new KeywordSearchCursor(1, 1) : new KeywordSearchCursor(8, 5, Context);
            return Task.FromResult(new KeywordSearchPage([work], cursor)
            {
                MatchedNames = [(id, request.ForceRefresh ? "新别名" : "旧别名")],
            });
        }
    }
}
