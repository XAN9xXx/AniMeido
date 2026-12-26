using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace AniMeido.Tests;

/// <summary>用内存目录走真实的推荐游标、补全窗口和页内排序。目录里没有待测个人评分。</summary>
public static class RecommendationRecallBenchmark
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    private sealed record Observation(int Id, double? Rating, bool Following = false);
    private sealed record Trial(Work[] Catalog, Observation[] History, bool Cold = false, bool RankOnly = false,
        DateOnly? AsOf = null, int Batches = 1, int[]? ReplayWindow = null);
    private sealed record Batch(int[] Window, int[] Page, int Details, int Queries);
    private sealed record Work(int Id, string[] Tags, int[] Studios, int Year, double Quality, long Votes = 0,
        DateOnly? AirDate = null, int[]? Actors = null, int[]? Prequels = null, long? Wishes = null,
        long? WishVotes = null, string WishPlatform = "mal")
    {
        internal DateOnly? Start => AirDate ?? (Year > 0 ? new DateOnly(Year, 1, 1) : null);
        internal Anime Anime => new(Id, "", null, [], Start,
            null, "", Year, 1, Score: Quality);

        internal RecommendationFeature[] Features(bool people)
        {
            var features = Tags.Select(t => new RecommendationFeature(RecommendationFeatureKind.Tag,
                RecommendationCandidateProvider.NormalizeTag(t), t)).ToList();
            if (people)
            {
                features.AddRange(Studios.Select(id => new RecommendationFeature(RecommendationFeatureKind.Studio,
                    id.ToString(CultureInfo.InvariantCulture), "")));
                if (Actors is not null)
                    features.AddRange(Actors.Select(id => new RecommendationFeature(RecommendationFeatureKind.VoiceActor,
                        id.ToString(CultureInfo.InvariantCulture), "")));
            }
            return features.ToArray();
        }
    }

    public static async Task<string> EvaluateAsync(string json)
    {
        var trial = JsonSerializer.Deserialize<Trial>(json, Options) ?? throw new JsonException();
        if (trial.ReplayWindow is not null && (trial.RankOnly || trial.Batches != 1))
            throw new JsonException("复排只适用于检索后的单批候选。");
        var today = trial.AsOf ?? new DateOnly(2021, 1, 1);
        var works = trial.Catalog.ToDictionary(w => w.Id);
        var history = trial.History.Select(r => new TasteObservation(r.Id, [],
            Status: r.Following ? AnimeTrackingStatus.Following : AnimeTrackingStatus.Completed,
            Rating: r.Rating)).ToArray();
        var positions = PersonalTasteModel.RatingPositions(history);
        var seeds = new List<RecommendationSeed>();
        foreach (var row in history)
        {
            var signal = WorkPreferenceEvaluator.Evaluate(row.Status, row.Rating, default, default, positions: positions).Signal;
            if (signal is not null) seeds.Add(new(row.AnimeId, "", signal.Weight, [signal]));
        }

        // 与产品一致，先照顾正反例和未评分的关注。已有标签缓存的作品不一定读取制作方。
        var ordered = seeds.OrderByDescending(s => Math.Abs(s.Weight)).ToArray();
        var full = ordered.Where(s => s.Weight > 0).Take(3).Concat(ordered.Where(s => s.Weight < 0).Take(3))
            .Concat(ordered.Where(s => s.Signals![0].Source == RecommendationEvidenceSource.Following).Take(3))
            .Concat(ordered).Select(s => s.AnimeId).Distinct().Take(30).ToHashSet();
        var rows = history.Select(r =>
        {
            var title = works[r.AnimeId];
            bool people = full.Contains(r.AnimeId);
            return trial.Cold && !people ? r : r with
            {
                Features = title.Features(people), PublicScore = title.Quality,
                PremiereYear = title.Year > 0 ? title.Year : null,
            };
        }).ToArray();
        var model = new PersonalTasteModel(rows, DateTimeOffset.UnixEpoch);
        var profile = RecommendationScorer.BuildProfile(seeds, rows.ToDictionary(r => r.AnimeId, r => r.Features), []);
        var withoutYear = new TasteRanking(model.Ranking.Basis with { PremiereEffects = null });
        var excluded = history.Select(r => r.AnimeId).ToHashSet();
        if (trial.RankOnly)
        {
            var pool = works.Values.Where(w => !excluded.Contains(w.Id))
                .Select(w => new RecommendationCandidate(w.Anime, w.Features(true))).ToArray();
            int[] Order(TasteRanking taste) => RecommendationScorer.Rank(profile, pool, today,
                requirePositiveMatch: false, taste: taste).Select(item => item.Anime.ID).ToArray();
            return JsonSerializer.Serialize(new { previous = Order(withoutYear), current = Order(model.Ranking) }, Options);
        }

        int[] Rank(IReadOnlyList<RecommendationCandidate> items, TasteRanking taste, IReadOnlySet<int>? completed = null,
            IReadOnlySet<int>? lastPage = null) =>
            RecommendationScorer.Rank(profile, items.Select(c => c with
            {
                RatingCount = works[c.Anime.ID].Votes,
                PrequelIds = completed is null ? [] : works[c.Anime.ID].Prequels ?? [],
            }).ToArray(), today, taste: taste, completed: completed, previous: lastPage).Select(r => r.Anime.ID).ToArray();

        var done = trial.Catalog.Any(w => w.Prequels is not null)
            ? trial.History.Where(h => !h.Following).Select(h => h.Id).ToHashSet() : null;
        if (trial.Batches > 1)
        {
            // 同一份偏好、相同的首批。用尽本轮即止，避免把新一轮计入去重和成本。
            async Task<List<Batch>> Collect(bool reuse)
            {
                var data = new Catalog(works, true);
                await using var provider = new RecommendationCandidateProvider(data, NullLogger<RecommendationCandidateProvider>.Instance);
                var round = provider.CreateRound(profile, excluded, today, model.Ranking);
                var batches = new List<Batch>();
                for (int i = 0; i < trial.Batches && round.HasMore; i++)
                {
                    var details = data.DetailCount;
                    var queries = data.Queries;
                    var items = await provider.GetNextWindowAsync(round, 30, default);
                    var page = Rank(items, model.Ranking, done, batches.LastOrDefault()?.Page.ToHashSet());
                    batches.Add(new(items.Select(c => c.Anime.ID).Order().ToArray(), page,
                        data.DetailCount - details, data.Queries - queries));
                    if (page.Length == 0) break;
                    round.Consume(page);
                    if (!reuse && round.HasMore && i + 1 < trial.Batches)
                        round = provider.CreateRound(profile, excluded.Concat(page).ToHashSet(), today, model.Ranking);
                }
                return batches;
            }

            return JsonSerializer.Serialize(new { restart = await Collect(false), reuse = await Collect(true) }, Options);
        }

        async Task<(RecommendationCandidateProvider.CandidateSource[] Found,
            IReadOnlyList<RecommendationCandidate> Window, Catalog Source,
            IReadOnlyList<RecommendationFeatureProfile> Sources)> Retrieve(
            IReadOnlyList<RecommendationFeatureProfile> inputs, TasteRanking taste, bool skipSeen)
        {
            var catalog = new Catalog(works, skipSeen);
            await using var provider = new RecommendationCandidateProvider(catalog, NullLogger<RecommendationCandidateProvider>.Instance);
            var round = provider.CreateRound(inputs, excluded, today, taste);
            var batch = await provider.GetNextWindowAsync(round, 30, default);
            return (round.Pending.Values.ToArray(), batch, catalog, round.Sources);
        }

        var (pending, window, source, sources) = await Retrieve(profile, model.Ranking, true);
        if (trial.ReplayWindow is { } proposed)
        {
            // 只替换进入详情窗口的名单。题材入口、探索标记和前作关系仍取自本次检索与目录。
            var found = pending.ToDictionary(c => c.Anime.ID);
            if (proposed.Length > 30 || proposed.Distinct().Count() != proposed.Length || proposed.Any(id => !found.ContainsKey(id)))
                throw new JsonException("复排名单应为本轮找到的至多 30 部不同作品。");
            var candidates = proposed.Select(id => new RecommendationCandidate(works[id].Anime, works[id].Features(true))
            {
                IsDiscovery = found[id].DiscoverySupport > 0 && works[id].Quality >= RecommendationTagPage.MinimumQuality,
            }).ToArray();
            return JsonSerializer.Serialize(new { entryPage = Rank(candidates, model.Ranking, done) }, Options);
        }

        // v16 按净分选检索入口，必须在同一份目录上重新取得候选，不能直接复用新版的候选。
        var previousProfile = profile.Select(p => p with { RatingSupport = 0 }).ToArray();
        var (before, _, previousSource, _) = await Retrieve(previousProfile, withoutYear, false);
        var ratingYears = new TasteRanking(model.Ranking.Basis with { PremiereEffects = model.RatingYearEffects });
        var (ratingPool, withoutPeriod, ratingSource, _) = await Retrieve(profile, ratingYears, true);
        var (_, noYearWindow, _, _) = await Retrieve(profile, withoutYear, true);
        // 原对照：首播年修正只来自评分差，补全前不做题材修正。实际排序仍用完整题材。
        var withoutNomination = new TasteRanking(ratingYears.Basis with { RatingEffects = null });
        var (priorPool, priorWindow, priorSource, _) = await Retrieve(profile, withoutNomination, true);
        var retrieved = pending.Select(c => c.Anime.ID).ToHashSet();
        int[] Window(IEnumerable<RecommendationCandidateProvider.CandidateSource> orderedSources) =>
            orderedSources.Take(30).Select(c => c.Anime.ID).ToArray();
        // v16 只在来源权重相同时使用标签返回的评分。仅改变检索的对照也沿用此规则。
        int[] LegacyWindow(RecommendationCandidateProvider.CandidateSource[] pool) =>
            Window(pool.OrderByDescending(c => c.SourceScore)
                .ThenByDescending(c => c.SourceFeatures.Any(f => f.Kind == RecommendationFeatureKind.Tag)
                    ? works[c.Anime.ID].Quality : 0).ThenBy(c => c.Anime.ID));
        var previous = LegacyWindow(before);
        var sourceOnly = LegacyWindow(pending);
        var quality = Window(pending.OrderByDescending(c => works[c.Anime.ID].Quality).ThenBy(c => c.Anime.ID));
        int[] Replay(IEnumerable<int> ids, TasteRanking taste) => Rank(ids.Select(id =>
            new RecommendationCandidate(works[id].Anime, works[id].Features(true))).ToArray(), taste);

        return JsonSerializer.Serialize(new
        {
            found = pending.Select(c => c.Anime.ID).Order(),
            tagSources = sources.Where(s => s.Feature.Kind == RecommendationFeatureKind.Tag && s.IsActiveForRecommendation)
                .ToDictionary(s => s.Feature.DisplayName, s => s.EffectiveScore),
            yearEffects = model.Ranking.Basis.PremiereEffects,
            samePool = retrieved.SetEquals(priorPool.Select(c => c.Anime.ID))
                && retrieved.SetEquals(ratingPool.Select(c => c.Anime.ID)),
            previousFound = before.Select(c => c.Anime.ID).Order(),
            previousWindow = previous.Order(),
            sourceWindow = sourceOnly.Order(),
            qualityWindow = quality.Order(),
            window = window.Select(w => w.Anime.ID).Order(),
            previousPage = Replay(previous, withoutYear),
            sourcePage = Replay(sourceOnly, withoutYear),
            qualityPage = Replay(quality, model.Ranking),
            withoutYearWindow = noYearWindow.Select(w => w.Anime.ID).Order(),
            withoutYearPage = Rank(noYearWindow, withoutYear),
            withoutNominationWindow = priorWindow.Select(w => w.Anime.ID).Order(),
            withoutNominationPage = Rank(priorWindow, ratingYears),
            ratingYearsWindow = withoutPeriod.Select(w => w.Anime.ID).Order(),
            ratingYearsPage = Rank(withoutPeriod, ratingYears),
            ratingYearsDiscoveries = withoutPeriod.Where(c => c.IsDiscovery).Select(c => c.Anime.ID).Order(),
            discoveries = window.Where(c => c.IsDiscovery).Select(c => c.Anime.ID).Order(),
            priorDiscoveries = priorWindow.Where(c => c.IsDiscovery).Select(c => c.Anime.ID).Order(),
            page = Rank(window, model.Ranking),
            // 同一批详情，只比较是否在接近的候选间优先推荐方便入门的作品。
            entryPage = done is null ? null : Rank(window, model.Ranking, done),
            details = source.DetailCount,
            queries = source.Queries,
            priorDetails = priorSource.DetailCount,
            priorQueries = priorSource.Queries,
            ratingYearsDetails = ratingSource.DetailCount,
            ratingYearsQueries = ratingSource.Queries,
            previousQueries = previousSource.Queries,
        }, Options);
    }

    private sealed class Catalog(Dictionary<int, Work> works, bool skipSeen) : IAnimeDataSource, IRecommendationTagSource
    {
        internal int DetailCount;
        internal int Queries;

        public Task<RecommendationTagPage[]> ReadTagPagesAsync(string tag, RecommendationTagRange[] ranges,
            Func<int, bool> excluded, CancellationToken ct) =>
            Task.FromResult(ranges.Select(range => ReadTagPage(tag, range, excluded)).ToArray());

        private RecommendationTagPage ReadTagPage(string tag, RecommendationTagRange range, Func<int, bool> excluded)
        {
            // 统计逻辑入口，而非线上请求；合并两个年代的传输不改变比较预算。
            Interlocked.Increment(ref Queries);
            // 不给人数即复现只看口碑的候选池；v16 在取页后才排除已看作品。
            var (offset, from, to) = range;
            var boundary = DateOnly.ParseExact((from ?? to)!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            var matches = works.Values.Where(w => w.Tags.Contains(tag) && w.Start is { } start &&
                (start >= boundary) == (from is not null))
                .OrderByDescending(w => w.Quality).ThenBy(w => w.Id)
                .Select(w => new RankedTagWork(w.Id, w.Quality, skipSeen ? w.Votes : 0)).ToArray();
            var page = RecommendationTagPage.Select(matches, offset, id => skipSeen && excluded(id));
            return new RecommendationTagPage(page.Ids.Select(id => works[id].Anime).ToList(),
                matches.Length, page.NextOffset, page.Discoveries,
                page.Ids.ToDictionary(id => id, id =>
                    new RecommendationBrief(works[id].Features(false), works[id].WishVotes ?? works[id].Votes,
                        works[id].Wishes, works[id].WishPlatform)));
        }

        public Task<(List<Anime> Results, int Total)> SearchByTagAsync(string tag, int offset, string sort,
            CancellationToken ct, string? airDateFrom = null, string? airDateTo = null) => throw new NotSupportedException();

        public Task<List<PersonWork>> GetPersonWorksAsync(int personId, CancellationToken ct)
        {
            Interlocked.Increment(ref Queries);
            // 输入目录给制作方、声优分配互不重叠的编号。
            return Task.FromResult(works.Values.Where(w => w.Studios.Contains(personId) || w.Actors?.Contains(personId) == true)
                .Select(w => new PersonWork(w.Id, "", null, Score: w.Quality, AirDate: w.Anime.AirDate)).ToList());
        }

        public Task<Anime?> GetAnimeDetailAsync(int id, CancellationToken ct)
        {
            Interlocked.Increment(ref DetailCount);
            return Task.FromResult<Anime?>(works[id].Anime);
        }

        public Task<List<Studio>> GetStudioAsync(int id, CancellationToken ct)
            => Task.FromResult(works[id].Studios.Select(s => new Studio(s, "", null)).ToList());
        public Task<List<Tag>> GetTagsAsync(int id, CancellationToken ct)
            => Task.FromResult(works[id].Tags.Select(t => new Tag(t)).ToList());
        public Task<List<VoiceActor>> GetCVsAsync(int id, CancellationToken ct)
            => Task.FromResult(works[id].Actors?.Select(a => new VoiceActor(a, "", null)).ToList() ?? []);
        public Task<List<Anime>> GetAnimeBySeasonAsync(int year, Season season, CancellationToken ct) => throw new NotSupportedException();
        public Task<List<Anime>> GetCurrentBroadcastScheduleAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<List<CharacterRole>> GetCharacterRolesAsync(int id, CancellationToken ct) => throw new NotSupportedException();
        public Task<(List<Anime> Results, int Total, int NextOffset)> SearchByKeywordAsync(
            string keyword, int offset, CancellationToken ct) => throw new NotSupportedException();
    }
}
