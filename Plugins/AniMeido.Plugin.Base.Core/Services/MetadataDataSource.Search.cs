using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Exceptions;
using System.Net;
using System.Text.Json;

namespace AniMeido.Plugin.Base.Services;

public sealed partial class MetadataDataSource : IKeywordSearchSource
{
    private const string LegacySearchVersion = "sql-1";

    internal async Task<ParticipantNamePage> SearchParticipantsAsync(string query, int offset, SearchContext? expected, CancellationToken ct)
    {
        var page = await SendJsonAsync<MetadataSearchPage>(
            $"/v1/search?type=participant&q={Uri.EscapeDataString(query)}&offset={offset}&limit={PageSize}", ct, new()).ConfigureAwait(false);
        if (!page.Matches(expected))
            throw MetadataServiceException.SearchFailure("search_context_changed", "资料已更新，请重新搜索。");
        if (page.Items.Count == 0 && offset < page.Total)
            throw new MetadataServiceException("资料服务未返回下一页，请重试。");
        var items = page.Items.Where(i => i.Id > 0).Select(i =>
        {
            var name = i.MainNames.Values.Any(s => !string.IsNullOrWhiteSpace(s)) ? EntityName(i.MainNames) : i.MatchedName;
            return new ParticipantNameResult(i.Id, name, i.MatchedName == name ? "" : i.MatchedName,
                ImageUrl("participant", i.Id, "avatar", false));
        }).ToList();
        return new(items, offset + page.Items.Count, page.Total, page.Context);
    }

    async Task<KeywordSearchPage> IKeywordSearchSource.SearchPageAsync(KeywordSearchRequest request, CancellationToken ct)
    {
        var budget = new ServiceReadBudget();
        var page = await ReadKeywordPageAsync(request, ct, budget).ConfigureAwait(false);
        return await PresentSearchPageAsync(page, request, ct, budget).ConfigureAwait(false);
    }

    private async Task<MetadataSearchPage> ReadKeywordPageAsync(KeywordSearchRequest request,
        CancellationToken ct, ServiceReadBudget budget)
    {
        var capability = await CachedAsync("metadata:search-capabilities", TimeSpan.FromMinutes(5), CacheVersion.ProbeFirst,
            b => SendJsonAsync<MetadataCapabilities>("/v1/version", ct, b), ct, budget).ConfigureAwait(false);
        var rule = capability.Data?.Search;
        var query = KeywordQuery.Create(request, rule);
        var current = new SearchContext(_dataVersion ?? "", rule?.SearchVersion ?? LegacySearchVersion, MetadataCalendar.Date(_time));
        var cached = await ReadCacheAsync<MetadataSearchPage>(query.PageKey(current)).ConfigureAwait(false);
        if (!request.ForceRefresh && cached is not null && cached.Matches(request.Expected)) return cached;

        MetadataSearchPage page;
        var generation = _cacheService.CaptureGeneration();
        try
        {
            page = await _requests.ReadAsync(query.Path,
                (response, token) => ReadKeywordResponseAsync(response, request, generation, token),
                ct, budget).ConfigureAwait(false);
        }
        catch (Exception error) when (!request.ForceRefresh && !ct.IsCancellationRequested && IsServiceFailure(error)
            && error is not MetadataServiceException { Code: "search_context_changed" or "full_sort_unavailable" })
        {
            var last = await _cacheService.GetCacheAllowExpiredAsync(query.LastKey).ConfigureAwait(false);
            var stale = await ReadCacheAsync<MetadataSearchPage>(last, expired: true).ConfigureAwait(false);
            if (stale is null || !stale.Matches(request.Expected))
            {
                if (error is MetadataServiceException) throw;
                throw new MetadataServiceException("搜索请求失败。", error);
            }
            stale.IsOffline = true;
            return stale;
        }

        ct.ThrowIfCancellationRequested();
        // 读取前的版本只用于查找。服务可能在请求期间更新，写入必须按实际响应定位。
        var savedKey = query.PageKey(page.Context);
        await _cacheService.SetCacheAsync(savedKey, JsonSerializer.Serialize(page, JsonOptions), TimeSpan.FromMinutes(5), generation).ConfigureAwait(false);
        await _cacheService.SetCacheAsync(query.LastKey, savedKey, TimeSpan.FromDays(30), generation).ConfigureAwait(false);
        return page;
    }

    private readonly record struct KeywordQuery(string Path, string CachePrefix)
    {
        internal string LastKey => CachePrefix + ":last";
        internal string PageKey(SearchContext context) =>
            $"{CachePrefix}:data:{context.DataVersion}:search:{context.SearchVersion}:day:{context.AsOf}";

        internal static KeywordQuery Create(KeywordSearchRequest request, MetadataSearchCapability? rule)
        {
            var format = request.Format switch
            {
                AnimeMediaFormat.Television => "tv",
                AnimeMediaFormat.Ova => "ova",
                AnimeMediaFormat.Movie => "movie",
                AnimeMediaFormat.Ona => "web",
                _ => null,
            };
            if (request.Complete && rule?.CompleteWorkSort != true)
                throw MetadataServiceException.SearchFailure("full_sort_unavailable", "当前搜索暂时支持按相关性浏览，完整排序需要更新搜索服务。");
            if (format is not null && rule is null)
                throw MetadataServiceException.SearchFailure("full_sort_unavailable", "当前搜索暂时支持按相关性浏览，作品形式筛选需要更新搜索服务。");

            var escaped = Uri.EscapeDataString(request.Keyword);
            var route = request.Complete ? "/v1/search/brief" : "/v1/search";
            var path = $"{route}?q={escaped}&type=work";
            if (format is not null) path += "&format=" + Uri.EscapeDataString(format);
            if (!request.Complete) path += $"&offset={request.Offset}&limit={PageSize}";
            if (request.Expected is { } expected && rule is not null)
                path += "&expectedDataVersion=" + Uri.EscapeDataString(expected.DataVersion)
                    + "&expectedSearchVersion=" + Uri.EscapeDataString(expected.SearchVersion)
                    + "&expectedAsOf=" + Uri.EscapeDataString(expected.AsOf);
            return new(path, $"metadata:keyword-v2:{escaped}:{format}:{request.Complete}:{request.Offset}");
        }
    }

    private async Task<MetadataSearchPage> ReadKeywordResponseAsync(HttpResponseMessage response,
        KeywordSearchRequest request, long generation, CancellationToken token)
    {
        var version = await ObserveVersionAsync(response, generation).ConfigureAwait(false);
        var json = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity)
        {
            var problem = JsonSerializer.Deserialize<MetadataProblem>(json, JsonOptions);
            throw MetadataServiceException.SearchFailure(problem?.Code ?? "search_failed",
                response.StatusCode == HttpStatusCode.Conflict ? "搜索结果已更新，请重新搜索。" : "结果较多，请缩小关键词或先选择作品形式后再排序。");
        }
        response.EnsureSuccessStatusCode();
        var result = JsonSerializer.Deserialize<MetadataSearchPage>(json, JsonOptions) ?? throw new JsonException("搜索结果为空。");
        result.DataVersion = version;
        result.FetchedAt = _time.GetUtcNow();
        if (result.SearchVersion.Length == 0) result.SearchVersion = LegacySearchVersion;
        if (result.AsOf.Length == 0) result.AsOf = MetadataCalendar.Date(_time);

        if (!result.Matches(request.Expected))
            throw MetadataServiceException.SearchFailure("search_context_changed", "搜索结果已更新，请重新搜索。");
        if (request.Complete)
        {
            if (!result.Complete || result.Total != result.Items.Count || result.Items.Select(i => i.Id).Distinct().Count() != result.Total)
                throw new MetadataServiceException("搜索结果未完整返回，请重试。");
        }
        else if (result.Items.Count == 0 && request.Offset < result.Total)
            throw new MetadataServiceException("搜索结果缺少下一页，请重试。");
        return result;
    }

    private async Task<KeywordSearchPage> PresentSearchPageAsync(MetadataSearchPage page, KeywordSearchRequest request,
        CancellationToken ct, ServiceReadBudget budget)
    {
        // 详情可能缺失。下一页必须跨过所有原始命中，而不是只跨过可显示的卡片。
        var cursor = new KeywordSearchCursor(page.Total, request.Offset + page.Items.Count,
            page.Context, page.Complete, page.IsOffline ? page.FetchedAt : null);
        var items = page.Complete
            ? ProjectCompleteResults(page, request.IncludeLowVotes)
            : await WorksByIdsAsync(page.Items.Select(i => i.Id), ct, budget, request.IncludeLowVotes, page.DataVersion).ConfigureAwait(false);
        if (page.Complete) ct.ThrowIfCancellationRequested();
        return new(items, cursor) { MatchedNames = page.Items.Select(hit => (hit.Id, hit.MatchedName)) };
    }

    private List<Anime> ProjectCompleteResults(MetadataSearchPage page, bool includeLowVotes)
    {
        var today = Today;
        return page.Items.Select(item =>
        {
            var (year, month) = SeasonDate(item.FirstDate);
            return new Anime(item.Id, EntityName(item.MainNames), null, [], StartDate(item.FirstDate),
                ImageUrl("work", item.Id, "cover", false), "", year, month,
                Score: CompositeRating.ScoreForRanking(item.Ratings, item.FirstDate, today, includeLowVotes),
                MediaFormat: MapMediaFormat(item.Format));
        }).ToList();
    }
}
