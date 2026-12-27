using AniMeido.Plugin.Base.Models;
using AniMeido.Contracts.Models;
using System.Globalization;
using System.Text.Json;

namespace AniMeido.Plugin.Base.Services;

public sealed partial class MetadataDataSource
{
    internal int KnownRecommendationId(int id)
    {
        if (!_knownMergedIds.TryGetValue(id, out var target)) return id;
        int remaining = _knownMergedIds.Count - 1;
        while (remaining-- > 0 && _knownMergedIds.TryGetValue(target, out var next))
            target = next;
        return target;
    }

    internal async Task<IReadOnlyDictionary<string, string>> GetContentVocabularyAsync(CancellationToken ct)
    {
        var page = await VocabAsync("tag", ct).ConfigureAwait(false);
        return page.Items.Where(v => v.Category == "tag" && !string.IsNullOrWhiteSpace(v.NameZh))
            .DistinctBy(v => v.Code).ToDictionary(v => v.Code, v => v.NameZh.Trim());
    }

    private static RecommendationBrief RecommendationSummary(MetadataWork work, List<MetadataVocab> vocab, DateOnly today)
    {
        var tags = RecommendationTags(TagCodes(work), vocab);
        var reports = from rating in work.Ratings
                      where CompositeRating.IsAvailable(rating, today)
                      from collection in work.Collections
                      where collection.Platform == rating.Platform && collection.Breakdown?.Wish is >= 0
                      orderby rating.Votes descending, rating.Platform
                      select new RecommendationBrief(tags, rating.Votes.GetValueOrDefault(),
                          collection.Breakdown!.Wish, rating.Platform);
        return reports.FirstOrDefault() ?? new(tags);
    }

    internal async Task<RecommendationCandidate[]> GetSeasonWithTagsAsync(
        int year, Season season, List<MetadataVocab> vocab, CancellationToken ct)
    {
        var page = await ReadSeasonAsync(year, season, ct).ConfigureAwait(false);
        return page.Items.Where(w => w.Id > 0).DistinctBy(w => w.Id)
            .Select(w => new RecommendationCandidate(MapAnime(w), RecommendationTags(TagCodes(w), vocab))).ToArray();
    }

    // 同一窗口的所有标签入口和详情共用词表。只共享本次尝试，失败不影响下一次。
    internal sealed class RecommendationWindow(MetadataDataSource source, CancellationToken token) : IRecommendationTagSource
    {
        private readonly Lazy<Task<List<MetadataVocab>>> _vocabulary = new(() => source.TagVocabAsync(token));
        internal Task<List<MetadataVocab>> Vocabulary => _vocabulary.Value;

        public async Task<RecommendationTagPage[]> ReadTagPagesAsync(string tag, RecommendationTagRange[] ranges,
            Func<int, bool> excluded, CancellationToken ct)
        {
            var budget = new ServiceReadBudget();
            var vocab = await Vocabulary.ConfigureAwait(false);
            var brief = await source.ReadTagBriefAsync(tag, vocab, ct, budget).ConfigureAwait(false);
            // 两个年代来自同一张榜单。各自计算前瞻和偏移，只合并拿摘要的请求。
            var slices = ranges.Select(range =>
            {
                var works = source.RankTagWorks(brief, "rank", range.From, range.To, ct);
                var page = RecommendationTagPage.Select(works, range.Offset,
                    id => excluded(id) || excluded(source.KnownRecommendationId(id)));
                return (page.Ids, Total: works.Count, page.NextOffset, page.Discoveries);
            }).ToArray();
            var today = source.Today;
            var summaries = await source.ReadWorkBatchesAsync(slices.SelectMany(s => s.Ids),
                work => (Anime: source.Summary(work), Brief: RecommendationSummary(work, vocab, today)),
                ct, budget).ConfigureAwait(false);
            var byId = summaries.ToDictionary(item => item.Anime.ID);
            return slices.Select(slice =>
            {
                var hits = slice.Ids.Where(byId.ContainsKey).Select(id => byId[id]).ToArray();
                return new RecommendationTagPage(hits.Select(item => item.Anime).ToList(),
                    slice.Total, slice.NextOffset, slice.Discoveries, hits.ToDictionary(item => item.Anime.ID, item => item.Brief));
            }).ToArray();
        }
    }

    // 预览只展示资料明确列出的直接前作，不另查关系树，也不判断用户是否看过。
    internal async Task<RecommendationPreview> GetRecommendationPreviewAsync(int id, CancellationToken ct)
    {
        var budget = new ServiceReadBudget();
        var work = await DetailAsync(id, ct, budget).ConfigureAwait(false);
        if (work is null) return new([], []);
        var vocab = await TagVocabAsync(ct, budget).ConfigureAwait(false);
        var prequels = work.RelatedWorks.Where(r => r.Relation == "prequel" && r.Id > 0
                && KnownRecommendationId(r.Id) != work.Id && !string.IsNullOrWhiteSpace(r.Title))
            .DistinctBy(r => KnownRecommendationId(r.Id)).Select(r => r.Title.Trim()).ToArray();
        return new(RecommendationTags(TagCodes(work), vocab), prequels);
    }

    internal static RecommendationFeature[] RecommendationTags(
        List<(string Category, string Code)> codes, List<MetadataVocab> vocab)
    {
        return codes.Select(code => vocab.FirstOrDefault(v => v.Category == code.Category && v.Code == code.Code))
            .OfType<MetadataVocab>().Select(v => TagFeature(v.NameZh) with { IsAttribute = v.Category != "tag" })
            .DistinctBy(tag => tag.Key).ToArray();
    }

    internal async Task<Dictionary<int, RecommendationReference>> ReadCachedReferencesAsync(
        IReadOnlyList<int> animeIds, IReadOnlySet<int> withPeople,
        IReadOnlyDictionary<string, string> vocabulary, CancellationToken ct)
    {
        var ids = animeIds.ToDictionary(id => $"metadata:detail:{id}");
        var cached = await _cacheService.ReadEntriesAsync(ids.Keys, (key, json) =>
        {
            try
            {
                if (withPeople.Contains(ids[key]))
                {
                    var full = JsonSerializer.Deserialize<MetadataDetail>(json, JsonOptions);
                    return Reference(full?.Data, vocabulary, true) ?? Unavailable(full?.Problem);
                }
                // 超出人物补全预算的作品只需题材、评分和前后作，不反序列化角色、职员等大集合。
                var detail = JsonSerializer.Deserialize<ShortDetail>(json, JsonOptions);
                var data = detail?.Data;
                return data is not { Id: > 0 } ? Unavailable(detail?.Problem) : Reference(new MetadataWork
                {
                    Id = data.Id, Tags = data.Tags ?? [], Names = data.Names ?? [], RelatedWorks = data.RelatedWorks ?? [],
                    Ratings = data.Ratings ?? [], FirstDate = data.FirstDate,
                }, vocabulary, false);

                // 有效期内的缺失回复已经查过，不能每轮都占掉其他作品的补查名额。
                RecommendationReference? Unavailable(MetadataProblem? problem) =>
                    problem?.Code is "not_found" or "deactivated" ? new(ids[key], "", [], []) : null;
            }
            catch (JsonException)
            {
                // 缓存损坏按缺失处理。正常详情读取会复核并清理损坏项。
                return null;
            }
        }, ct).ConfigureAwait(false);

        var result = new Dictionary<int, RecommendationReference>();
        foreach (var (key, item) in cached)
        {
            var id = ids[key];
            if (item.AnimeId != id)
            {
                RememberMergedIdentity(id, item.AnimeId);
                QueueMergedCheck(id);
            }
            result[id] = item;
        }
        return result;
    }

    internal async Task<RecommendationReference?> FetchReferenceAsync(int id, bool withPeople,
        IReadOnlyDictionary<string, string> vocabulary, CancellationToken ct) =>
        Reference(await DetailAsync(id, ct).ConfigureAwait(false), vocabulary, withPeople);

    private RecommendationReference? Reference(MetadataWork? work,
        IReadOnlyDictionary<string, string> vocabulary, bool withPeople)
    {
        if (work is not { Id: > 0 }) return null;
        var features = work.Tags.Where(vocabulary.ContainsKey).Select(code => TagFeature(vocabulary[code]))
            .DistinctBy(f => f.Key).ToList();
        if (withPeople)
            AddPeople(features, Studios(work), VoiceActors(work));
        var links = work.RelatedWorks.Where(r => r.Relation is "prequel" or "sequel" && r.Id > 0)
            .Select(r => r.Id).Distinct().ToArray();
        return new(work.Id, Title(work.Names), features, links,
            CompositeRating.ScoreForRanking(work.Ratings, work.FirstDate, Today), StartDate(work.FirstDate)?.Year);
    }

    private static void AddPeople(List<RecommendationFeature> features, IEnumerable<Studio> studios, IEnumerable<VoiceActor> actors)
    {
        features.AddRange(studios.Select(s => new RecommendationFeature(
            RecommendationFeatureKind.Studio, s.ID.ToString(CultureInfo.InvariantCulture), s.Name)));
        features.AddRange(actors.Select(a => new RecommendationFeature(
            RecommendationFeatureKind.VoiceActor, a.VoiceActorId.ToString(CultureInfo.InvariantCulture), a.Name)));
    }

    private static RecommendationFeature TagFeature(string name) =>
        new(RecommendationFeatureKind.Tag, RecommendationCandidateProvider.NormalizeTag(name), name.Trim());

    private sealed record ShortDetail(ShortWork? Data, MetadataProblem? Problem);
    private sealed record ShortWork(int Id, List<string>? Tags, List<MetadataName>? Names,
        List<MetadataRelatedWork>? RelatedWorks, List<MetadataRating>? Ratings, string? FirstDate);
}
