using AniMeido.Plugin.Base.Models;
using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Exceptions;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using System.Collections.Concurrent;

namespace AniMeido.Plugin.Base.Services;

public sealed partial class MetadataDataSource : IAnimeDataSource, IMetadataCacheScope
{
    MetadataCacheStamp IMetadataCacheScope.CacheStamp => new(
        Volatile.Read(ref _dataVersion), _cacheService.CaptureGeneration());

    private const int PageSize = 20;
    private readonly PublicServiceRequests _requests;
    private readonly ILogger<MetadataDataSource> _logger;
    private readonly CacheService _cacheService;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<int, int> _knownMergedIds = new();
    private DateOnly Today => MetadataCalendar.Today(_time);

    public static MetadataDataSource Create(HttpClient client, CacheService cache, ILogger<MetadataDataSource> logger)
    {
        MetadataServiceSettings.ConfigureClient(client);
        return new MetadataDataSource(logger, client, cache);
    }

    internal MetadataDataSource(ILogger<MetadataDataSource> logger, HttpClient httpClient,
        CacheService cacheService, TimeProvider? time = null)
        : this(logger, new PublicServiceRequests(httpClient ?? throw new ArgumentNullException(nameof(httpClient)), time: time, logger: logger), cacheService, time)
    {
    }

    internal MetadataDataSource(ILogger<MetadataDataSource> logger, PublicServiceRequests requests,
        CacheService cacheService, TimeProvider? time = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _requests = requests;
        _cacheService = cacheService ?? throw new ArgumentNullException(nameof(cacheService));
        _time = time ?? TimeProvider.System;
    }

    private async Task<MetadataPage<T>> FetchPagesAsync<T>(string path, CancellationToken ct, ServiceReadBudget budget)
    {
        var all = new MetadataPage<T>();
        var offset = 0;
        while (true)
        {
            var separator = path.Contains('?') ? '&' : '?';
            var page = await SendJsonAsync<MetadataPage<T>>($"{path}{separator}offset={offset}&limit=100", ct, budget)
                .ConfigureAwait(false);
            if (offset == 0) all.DataVersion = page.DataVersion;
            else if (all.DataVersion != page.DataVersion)
                throw new MetadataServiceException("分页期间资料版本变化，请重试。");
            if (page.Items.Count == 0 && offset < page.Total)
                throw new MetadataServiceException("资料服务在完整读取分页前返回了空页。");
            all.Items.AddRange(page.Items);
            all.Total = page.Total;
            offset += page.Items.Count;
            if (offset >= page.Total) return all;
        }
    }

    private Task<MetadataPage<MetadataWork>> ReadSeasonAsync(int year, Season season, CancellationToken ct)
    {
        if (!Enum.IsDefined(season)) throw new ArgumentOutOfRangeException(nameof(season));
        return CachedAsync($"metadata:season:{year}:{season}", TimeSpan.FromHours(12), CacheVersion.ProbeFirst,
            readBudget => FetchPagesAsync<MetadataWork>($"/v1/works?season={year:D4}-{SeasonHelper.ToMonth(season):D2}", ct, readBudget), ct);
    }

    public async Task<List<Anime>> GetAnimeBySeasonAsync(int year, Season season, CancellationToken ct)
    {
        var result = await ReadSeasonAsync(year, season, ct).ConfigureAwait(false);
        return result.Items.Where(w => w.Id > 0).DistinctBy(w => w.Id).Select(w => MapAnime(w)).ToList();
    }

    public async Task<List<Anime>> GetCurrentBroadcastScheduleAsync(CancellationToken ct)
    {
        var date = MetadataCalendar.Today(_time).ToString("yyyy-MM-dd");
        var result = await CachedAsync($"metadata:airing:{date}", TimeSpan.FromHours(12), CacheVersion.ProbeFirst,
            readBudget => SendJsonAsync<MetadataPage<MetadataWork>>($"/v1/works/airing?date={date}", ct, readBudget), ct)
            .ConfigureAwait(false);
        return result.Items.Where(w => w.Id > 0).DistinctBy(w => w.Id).Select(w => MapAnime(w)).ToList();
    }

    private async Task<MetadataDetail> FetchDetailAsync(int id, CancellationToken ct, ServiceReadBudget budget, bool followMerge = true)
    {
        var result = await SendJsonAsync<MetadataDetail>($"/v1/works/{id}", ct, budget,
            static (json, version) => new MetadataDetail
            {
                DataVersion = version,
                Problem = JsonSerializer.Deserialize<MetadataProblem>(json, JsonOptions)
                    ?? throw new JsonException("资料服务返回空的错误响应。"),
            }).ConfigureAwait(false);
        if (result.Problem is { Code: "merged", MergedInto: > 0 } problem && followMerge && problem.MergedInto != id)
        {
            RememberMergedIdentity(id, problem.MergedInto.Value);
            QueueMergedCheck(id);
            return await FetchDetailAsync(problem.MergedInto.Value, ct, budget, followMerge: false).ConfigureAwait(false);
        }
        if (result.Problem is { Code: not ("merged" or "not_found" or "deactivated") })
            throw new MetadataServiceException("资料服务返回未知的 404 错误。");
        return result;
    }

    private async Task<MetadataWork?> DetailAsync(int id, CancellationToken ct, ServiceReadBudget? budget = null,
        Predicate<MetadataDetail>? acceptCache = null)
    {
        ct.ThrowIfCancellationRequested();
        if (id <= 0) return null;
        var detail = await CachedAsync($"metadata:detail:{id}", TimeSpan.FromDays(7), CacheVersion.Unversioned,
            readBudget => FetchDetailAsync(id, ct, readBudget), ct, budget, acceptCache: acceptCache).ConfigureAwait(false);
        if (detail.Data is { Id: > 0 } work && work.Id != id)
        {
            RememberMergedIdentity(id, work.Id);
            QueueMergedCheck(id);
        }
        return detail.Data;
    }

    internal void RememberMergedIdentity(int from, int to) => _knownMergedIds[from] = to;

    internal HashSet<int> ExpandKnownMergedIds(IEnumerable<int> ids)
    {
        var expanded = ids.ToHashSet();
        var pending = new Queue<int>(expanded);
        while (pending.TryDequeue(out var id))
            if (_knownMergedIds.TryGetValue(id, out var target) && expanded.Add(target)) pending.Enqueue(target);
        return expanded;
    }

    internal async Task<(RecommendationCandidate? Candidate, List<(string Category, string Code)> Tags)>
        GetRecommendationDetailAsync(int id, CancellationToken ct)
    {
        if (await DetailAsync(id, ct).ConfigureAwait(false) is not { } work) return (null, []);
        return (MapRecommendation(work), TagCodes(work));
    }

    private RecommendationCandidate MapRecommendation(MetadataWork work)
    {
        var anime = MapAnime(work, detail: true);
        var features = new List<RecommendationFeature>();
        AddPeople(features, Studios(work), anime.CVs);
        var today = Today;
        var candidate = new RecommendationCandidate(anime, features)
        {
            RatingCount = work.Ratings.Max(r => CompositeRating.IsAvailable(r, today) ? r.Votes : null) ?? 0,
            PrequelIds = work.RelatedWorks.Where(r => r.Relation == "prequel" && r.Id > 0)
                .Select(r => r.Id).ToArray(),
        };
        if (anime.AirDate.HasValue) return candidate;
        if (work.FirstDate is not { Length: 4 or 7 } raw || StartDate(raw) is not { } start)
            return candidate with { Anime = anime with { SeasonYear = 0, SeasonMonth = 0 } };

        // 只用于推荐年代比较，不把用于比较的月末或年末写成实际首播日。
        var month = raw.Length == 4 ? 12 : start.Month;
        return candidate with
        {
            Anime = anime with { SeasonYear = start.Year },
            PartialDateEnd = new DateOnly(start.Year, month, DateTime.DaysInMonth(start.Year, month)),
        };
    }

    public async Task<Anime?> GetAnimeDetailAsync(int animeID, CancellationToken ct) =>
        await DetailAsync(animeID, ct).ConfigureAwait(false) is { } work ? MapAnime(work, detail: true) : null;

    internal async Task<IReadOnlyList<MetadataSeriesEdge>> GetSeriesAsync(int id, CancellationToken ct)
    {
        var response = await CachedAsync($"metadata:series:{id}", TimeSpan.FromDays(7), CacheVersion.Unversioned,
            budget => SendJsonAsync<MetadataSeries>($"/v1/works/{id}/series", ct, budget), ct).ConfigureAwait(false);
        return response.Data;
    }

    internal async Task<MetadataPresentationDetails?> GetPresentationDetailsAsync(int animeId, CancellationToken ct)
    {
        try
        {
            var work = await DetailAsync(animeId, ct).ConfigureAwait(false);
            return work is null ? null : new MetadataPresentationDetails(work.Ratings, work.FirstDate, Today, work.MusicReleases, work.RelatedWorks);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && IsServiceFailure(ex))
        {
            if (ex is not MetadataServiceException { IsRateLimited: true })
                _logger.LogWarning(ex, "Supplementary work details unavailable for {AnimeId}", animeId);
            return null;
        }
    }

    public async Task<List<Studio>> GetStudioAsync(int animeID, CancellationToken ct) =>
        await DetailAsync(animeID, ct).ConfigureAwait(false) is { } work ? Studios(work) : [];

    public async Task<List<VoiceActor>> GetCVsAsync(int animeID, CancellationToken ct) =>
        await DetailAsync(animeID, ct).ConfigureAwait(false) is { } work ? VoiceActors(work) : [];

    public async Task<List<CharacterRole>> GetCharacterRolesAsync(int animeID, CancellationToken ct)
    {
        var work = await DetailAsync(animeID, ct).ConfigureAwait(false);
        return work is null ? [] : Characters(work).Where(c => c.Character.Id > 0)
            .Select(c => new CharacterRole(c.Character.Id, EntityName(c.Character.MainNames), null,
                ImageUrl("character", c.Character.Id, "character", true),
                c.Cv.Where(v => v.Id > 0).DistinctBy(v => v.Id).Select(VoiceActor).ToList())).ToList();
    }

    private Task<MetadataPage<MetadataVocab>> VocabAsync(string category, CancellationToken ct, ServiceReadBudget? budget = null) =>
        CachedAsync($"metadata:vocab:{category}", TimeSpan.FromDays(7), CacheVersion.ProbeFirst,
            readBudget => SendJsonAsync<MetadataPage<MetadataVocab>>($"/v1/vocab?category={category}", ct, readBudget), ct, budget);

    internal async Task<List<MetadataVocab>> TagVocabAsync(CancellationToken ct, ServiceReadBudget? budget = null)
    {
        budget ??= new();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var pages = new List<MetadataPage<MetadataVocab>>();
            foreach (var category in new[] { "tag", "format", "country", "source_type" })
                pages.Add(await VocabAsync(category, ct, budget).ConfigureAwait(false));
            if (pages.Select(p => p.DataVersion).Distinct().Count() == 1)
                return pages.SelectMany(p => p.Items).ToList();
            if (attempt == 0)
                _logger.LogWarning("Metadata version changed while reading tag vocabularies; retrying");
        }
        throw new MetadataServiceException("读取标签词表期间资料版本变化，请重试。");
    }

    public async Task<List<Tag>> GetTagsAsync(int animeID, CancellationToken ct)
    {
        var budget = new ServiceReadBudget();
        var work = await DetailAsync(animeID, ct, budget).ConfigureAwait(false);
        if (work is null) return [];
        var vocab = await TagVocabAsync(ct, budget).ConfigureAwait(false);
        return TagCodes(work).Select(code => vocab.FirstOrDefault(v => v.Category == code.Category && v.Code == code.Code))
            .Where(v => v is not null).Select(v => new Tag(v!.NameZh)).DistinctBy(t => t.Name).ToList();
    }

    public Task<List<Anime>> GetWorkSummariesAsync(IEnumerable<int> ids, CancellationToken ct)
        => WorksByIdsAsync(ids, ct, includeLowVotes: true);

    private Task<List<Anime>> WorksByIdsAsync(IEnumerable<int> ids, CancellationToken ct, ServiceReadBudget? budget = null, bool includeLowVotes = false, string? expectedVersion = null)
        => ReadWorkBatchesAsync(ids, work => Summary(work, includeLowVotes), ct, budget, expectedVersion);

    private Anime Summary(MetadataWork work, bool includeLowVotes = false)
        => MapAnime(work, includeLowVotes: includeLowVotes) with { AirDate = StartDate(work.FirstDate) };

    private static string WorksKey(string query) => $"metadata:works:{query}";

    private static bool HasPublicCard(MetadataWork work)
        => work.Id > 0 && work.Status is not ("merged" or "deactivated" or "not_found");

    private async Task<List<T>> ReadWorkBatchesAsync<T>(IEnumerable<int> ids, Func<MetadataWork, T> map,
        CancellationToken ct, ServiceReadBudget? budget, string? expectedVersion = null, bool trackedCards = false)
    {
        budget ??= new();
        var requested = ids.Where(id => id > 0).Distinct().ToList();
        if (requested.Count == 0) return [];
        var items = new Dictionary<int, T>();
        // 按固定 ID 分批，使评分门槛和排序切换复用同一份原始响应缓存。
        foreach (var batch in requested.Order().Chunk(100))
        {
            var query = string.Join(',', batch);
            var response = await CachedAsync(WorksKey(query), TimeSpan.FromHours(12),
                trackedCards ? CacheVersion.UseLastKnown : CacheVersion.ProbeFirst,
                readBudget => SendJsonAsync<MetadataPage<MetadataWork>>($"/v1/works?ids={query}", ct, readBudget),
                ct, budget, acceptCache: trackedCards ? CanReadTrackedBatch : null)
                .ConfigureAwait(false);
            if (expectedVersion is not null && response.DataVersion != expectedVersion)
                throw MetadataServiceException.SearchFailure("search_context_changed", "搜索结果已更新，请重新搜索。");
            foreach (var work in response.Items.Where(HasPublicCard))
                items[work.Id] = map(work);
        }
        // 批量响应按服务顺序返回，必须还原搜索/本地排序选出的页内顺序。
        return requested.Where(items.ContainsKey).Select(id => items[id]).ToList();
    }

    public async Task<(List<Anime> Results, int Total, int NextOffset)> SearchByKeywordAsync(string keyword, int offset, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        if (string.IsNullOrWhiteSpace(keyword)) return ([], 0, offset);
        var budget = new ServiceReadBudget();
        var query = Uri.EscapeDataString(keyword);
        var response = await CachedAsync($"metadata:search:{query}:{offset}", TimeSpan.FromMinutes(5), CacheVersion.ProbeFirst,
            readBudget => SendJsonAsync<MetadataPage<MetadataSearchItem>>($"/v1/search?q={query}&type=work&offset={offset}&limit={PageSize}", ct, readBudget), ct, budget)
            .ConfigureAwait(false);
        if (response.Items.Count == 0 && offset < response.Total)
            throw new MetadataServiceException("资料服务在完整读取搜索分页前返回了空页。");
        return (await WorksByIdsAsync(response.Items.Select(i => i.Id), ct, budget).ConfigureAwait(false),
            response.Total, offset + response.Items.Count);
    }

    public async Task<(List<Anime> Results, int Total)> SearchByTagAsync(string tag, int offset, string sort,
        CancellationToken ct, string? airDateFrom = null, string? airDateTo = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        var budget = new ServiceReadBudget();
        var works = await FindTagWorksAsync(tag, sort, airDateFrom, airDateTo, ct, budget).ConfigureAwait(false);
        var ids = works.Skip(offset).Take(PageSize).Select(w => w.Id);
        return (await WorksByIdsAsync(ids, ct, budget).ConfigureAwait(false), works.Count);
    }

    internal async Task<List<Anime>> SearchAllByTagAsync(
        string tag, string sort, string? airDateFrom, string? airDateTo, CancellationToken ct, bool includeLowVotes = false)
    {
        var budget = new ServiceReadBudget();
        // 页面保留全部作品，切换到日期排序时仍能浏览低票和未播作品。
        var works = await FindTagWorksAsync(tag, sort, airDateFrom, airDateTo, ct, budget,
            includeLowVotes, rankedOnly: false).ConfigureAwait(false);
        return await WorksByIdsAsync(works.Select(w => w.Id), ct, budget, includeLowVotes).ConfigureAwait(false);
    }

    private async Task<List<RankedTagWork>> FindTagWorksAsync(
        string tag, string sort, string? airDateFrom, string? airDateTo, CancellationToken ct, ServiceReadBudget budget,
        bool includeLowVotes = false, bool rankedOnly = true)
    {
        var vocab = await TagVocabAsync(ct, budget).ConfigureAwait(false);
        var brief = await ReadTagBriefAsync(tag, vocab, ct, budget).ConfigureAwait(false);
        return RankTagWorks(brief, sort, airDateFrom, airDateTo, ct, includeLowVotes, rankedOnly);
    }

    private async Task<List<MetadataBrief>> ReadTagBriefAsync(
        string tag, List<MetadataVocab> vocab, CancellationToken ct, ServiceReadBudget budget)
    {
        var entry = vocab.FirstOrDefault(v => v.NameZh == tag);
        if (entry is null)
        {
            _logger.LogWarning("Unknown metadata tag name: {Tag}", tag);
            return [];
        }
        var filter = $"{TagParameter(entry.Category)}={Uri.EscapeDataString(entry.Code)}";
        var response = await CachedAsync($"metadata:brief:{filter}", TimeSpan.FromHours(12), CacheVersion.ProbeFirst,
            readBudget => SendJsonAsync<MetadataPage<MetadataBrief>>($"/v1/brief?{filter}", ct, readBudget), ct, budget).ConfigureAwait(false);
        return response.Items;
    }

    private List<RankedTagWork> RankTagWorks(IEnumerable<MetadataBrief> brief, string sort,
        string? airDateFrom, string? airDateTo, CancellationToken ct, bool includeLowVotes = false, bool rankedOnly = true)
    {
        var from = FullDate(airDateFrom);
        var to = FullDate(airDateTo);
        var items = brief.Where(i => i.Id > 0).DistinctBy(i => i.Id);
        // 只有年或年月的首播日期按该年、该月的 1 日比较，否则新番和待播作品会被整体滤掉。
        if (from.HasValue) items = items.Where(i => StartDate(i.FirstDate) >= from.Value);
        if (to.HasValue) items = items.Where(i => StartDate(i.FirstDate) < to.Value);
        var today = Today;
        var ranked = sort switch
        {
            "rank" => items.Select(item =>
                {
                    var rating = CompositeRating.Calculate(item.Ratings, item.FirstDate, today);
                    double? score = rating is { } value && value.IsEligible(includeLowVotes) ? value.Score : null;
                    return (Work: item, Hit: new RankedTagWork(item.Id, score, rating?.MaximumVotes ?? 0));
                })
                .Where(item => !rankedOnly || item.Hit.Score.HasValue)
                .OrderByDescending(item => item.Hit.Score)
                .ThenByDescending(item => BangumiRating(item.Work.Ratings)?.Score)
                .ThenByDescending(item => BangumiRating(item.Work.Ratings)?.Votes)
                .ThenBy(item => item.Work.Id).Select(item => item.Hit),
            "date" => items.OrderByDescending(i => i.FirstDate, StringComparer.Ordinal).ThenBy(i => i.Id)
                .Select(item => new RankedTagWork(item.Id, null, 0)),
            _ => items.Select(item => new RankedTagWork(item.Id, null, 0)),
        };
        var result = ranked.ToList();
        ct.ThrowIfCancellationRequested();
        return result;
    }

    public async Task<List<PersonWork>> GetPersonWorksAsync(int personId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (personId <= 0) return [];
        var response = await CachedAsync($"metadata:person-works:{personId}", TimeSpan.FromDays(7), CacheVersion.Unversioned,
            readBudget => FetchPagesAsync<MetadataPersonWork>($"/v1/participants/{personId}/works", ct, readBudget), ct).ConfigureAwait(false);
        return await MapPersonWorksAsync(response.Items, ct).ConfigureAwait(false);
    }

    internal async Task<List<PersonWork>> GetStudioWorksAsync(int studioId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (studioId <= 0) return [];
        var response = await CachedAsync($"metadata:studio-works:{studioId}", TimeSpan.FromDays(7), CacheVersion.Unversioned,
            budget => FetchPagesAsync<MetadataPersonWork>($"/v1/participants/{studioId}/works?relation=staff", ct, budget), ct).ConfigureAwait(false);
        // 反查和详情使用同一组制作方职务；只做片头动画的公司不算整部作品的制作方。
        var items = response.Items.Where(i => i.Role is not null && StudioRoles.Contains(i.Role)).ToList();
        return await MapPersonWorksAsync(items, ct).ConfigureAwait(false);
    }

    internal async Task<IReadOnlyList<ParticipantAlbum>> GetParticipantAlbumsAsync(int id, CancellationToken ct)
    {
        var page = await CachedAsync($"metadata:participant-albums:{id}", TimeSpan.FromDays(7), CacheVersion.Unversioned,
            budget => FetchPagesAsync<ParticipantAlbum>($"/v1/participants/{id}/albums", ct, budget), ct).ConfigureAwait(false);
        return page.Items;
    }

    internal async Task<List<PersonWork>> GetParticipantCreditsAsync(int personId, CancellationToken ct)
    {
        var response = await CachedAsync($"metadata:participant-credits:{personId}", TimeSpan.FromDays(7), CacheVersion.Unversioned, async budget =>
        {
            var path = $"/v1/participants/{personId}/works?relation=";
            var cv = await FetchPagesAsync<MetadataPersonWork>(path + "cv", ct, budget).ConfigureAwait(false);
            var staff = await FetchPagesAsync<MetadataPersonWork>(path + "staff", ct, budget).ConfigureAwait(false);
            if (cv.DataVersion != staff.DataVersion) throw new MetadataServiceException("资料已更新，请重试。");
            cv.Items.AddRange(staff.Items);
            cv.Total = cv.Items.Count;
            return cv;
        }, ct).ConfigureAwait(false);
        return await MapPersonWorksAsync(response.Items, ct).ConfigureAwait(false);
    }

    private async Task<List<PersonWork>> MapPersonWorksAsync(IReadOnlyList<MetadataPersonWork> items, CancellationToken ct)
    {
        var roles = items.Any(i => i.Role is not null)
            ? (await VocabAsync("staff_role", ct).ConfigureAwait(false)).Items : [];
        return items.Where(i => i.Work.Id > 0).GroupBy(i => i.Work.Id).Select(group =>
        {
            var work = group.First().Work;
            var staff = group.Select(i => i.Role is null && i.Character is not null ? "配音"
                : roles.FirstOrDefault(v => v.Code == i.Role)?.NameZh ?? i.Role).Where(s => s is not null).Distinct();
            return new PersonWork(work.Id, EntityName(work.MainNames), string.Join("、", staff),
                ImageUrl("work", work.Id, "cover", false), CompositeRating.ScoreForRanking(work.Ratings, work.FirstDate, Today), FullDate(work.FirstDate));
        }).ToList();
    }
}
