using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace AniMeido.Tests;

public class RecommendationCandidateProviderTests
{
    [Fact]
    public async Task GetFeaturesAsync_LimitsAllRemoteRequestsToFour()
    {
        var dataSource = new ConcurrentFeatureDataSource();
        await using var provider = new RecommendationCandidateProvider(
            dataSource,
            NullLogger<RecommendationCandidateProvider>.Instance);
        var seeds = Enumerable.Range(1, 12)
            .Select(id => new RecommendationSeed(id, $"番剧 {id}", 1))
            .ToArray();

        var reading = provider.GetFeaturesAsync(seeds, CancellationToken.None);
        try
        {
            await dataSource.FourInFlight.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(reading.IsCompleted);
        }
        finally
        {
            dataSource.Release();
        }

        var result = await reading.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(12, result.Count);
        Assert.Equal(4, dataSource.MaximumConcurrency);
        Assert.All(result.Values, features => Assert.Equal(3, features.Count));
    }

    [Fact]
    public async Task References_KeepUsableCategoriesAndSeparateStudioAndVoiceActorWithTheSameId()
    {
        var source = new PartialFeatureSource();
        await using var provider = new RecommendationCandidateProvider(source, NullLogger<RecommendationCandidateProvider>.Instance);
        var references = await provider.ReadReferencesAsync([new(1, "", 1), new(2, "已有标题", 1)], [], default);

        var studio = new RecommendationFeature(RecommendationFeatureKind.Studio, "7", "制作方");
        var actor = new RecommendationFeature(RecommendationFeatureKind.VoiceActor, "7", "配音");
        Assert.Equal(AnimeTitleFallback.Untitled, references[1].Title);
        Assert.Equal([new RecommendationFeature(RecommendationFeatureKind.Tag, "SCI-FI", "Sci-Fi"), studio, actor],
            references[1].Features);
        Assert.Equal("已有标题", references[2].Title);
        Assert.Equal([studio, actor], references[2].Features);
        Assert.Equal(0, source.UnexpectedCalls);
    }

    [Fact]
    public async Task Preview_DistinguishesMissingTagsFromFailure_AndUsesTheSameNormalizedTag()
    {
        var source = new PartialFeatureSource();
        await using var provider = new RecommendationCandidateProvider(source, NullLogger<RecommendationCandidateProvider>.Instance);
        var tag = Assert.Single((await provider.GetPreviewAsync(1, default)).Tags);
        Assert.Equal(new RecommendationFeature(RecommendationFeatureKind.Tag, "SCI-FI", "Sci-Fi"), tag);
        await Assert.ThrowsAsync<HttpRequestException>(() => provider.GetPreviewAsync(2, default));
        Assert.Empty((await provider.GetPreviewAsync(3, default)).Tags);
        Assert.Equal(0, source.UnexpectedCalls);
    }

    [Fact]
    public async Task TagCandidate_PreservesSourceFeatureForFinalScoring()
    {
        await using var provider = new RecommendationCandidateProvider(
            new TagCandidateDataSource(),
            NullLogger<RecommendationCandidateProvider>.Instance);
        var profile = RecommendationScorer.BuildProfile(
            [],
            new Dictionary<int, IReadOnlyList<RecommendationFeature>>(),
            [],
            ["科幻"]);

        var round = new CandidateRound(profile, new HashSet<int>(), new(2026, 8, 1), TasteRanking.WithoutHistory());
        var candidates = await provider.GetNextWindowAsync(round, 30,
            CancellationToken.None);

        var candidate = Assert.Single(candidates);
        Assert.Contains(
            candidate.Features,
            feature => feature.Kind == RecommendationFeatureKind.Tag
                && feature.Key == "科幻");
        var result = RecommendationScorer.Personalized(round.Taste).RankPage(
            profile,
            candidates,
            round.Today);
        Assert.Contains("收藏了标签", Assert.Single(result).ReasonSummary);
    }

    [Fact]
    public async Task SavedTag_IsNotDisplacedByHigherInferredSourceTags()
    {
        var dataSource = new TagCandidateDataSource();
        await using var provider = new RecommendationCandidateProvider(
            dataSource,
            NullLogger<RecommendationCandidateProvider>.Instance);
        var profile = Enumerable.Range(0, 7)
            .Select(index => new RecommendationFeatureProfile(
                new RecommendationFeature(
                    RecommendationFeatureKind.Tag,
                    $"INFERRED-{index}",
                    $"推断标签 {index}"),
                10 - index,
                null,
                []))
            .Append(new RecommendationFeatureProfile(
                new RecommendationFeature(
                    RecommendationFeatureKind.Tag,
                    "百合",
                    "百合"),
                2.5,
                null,
                [],
                IsSavedTag: true))
            .ToArray();

        var round = new CandidateRound(profile, new HashSet<int>(), new(2026, 11, 12), TasteRanking.WithoutHistory());
        await provider.GetNextWindowAsync(round, 30, CancellationToken.None);

        Assert.Contains("百合", dataSource.SearchedTags);
    }

    [Fact]
    public async Task SavedTag_ReservesCandidatesForFeatureEnrichment()
    {
        await using var provider = new RecommendationCandidateProvider(
            new DistinctTagCandidateDataSource(),
            NullLogger<RecommendationCandidateProvider>.Instance);
        var profile = Enumerable.Range(0, 7)
            .Select(index => new RecommendationFeatureProfile(
                new RecommendationFeature(
                    RecommendationFeatureKind.Tag,
                    $"INFERRED-{index}",
                    $"推断标签 {index}"),
                20 - index,
                null,
                []))
            .Append(new RecommendationFeatureProfile(
                new RecommendationFeature(
                    RecommendationFeatureKind.Tag,
                    "百合",
                    "百合"),
                2.5,
                null,
                [],
                IsSavedTag: true))
            .ToArray();

        var round = new CandidateRound(profile, new HashSet<int>(), new(2026, 8, 1), TasteRanking.WithoutHistory());
        var candidates = await provider.GetNextWindowAsync(round, 30,
            CancellationToken.None);

        Assert.Contains(candidates, candidate => candidate.Features.Any(
            feature => feature.Kind == RecommendationFeatureKind.Tag
                && feature.Key == "百合"));
    }

    [Fact]
    public async Task CandidateRound_PaginatesWithoutRepeatingShownItems()
    {
        var source = new PagedTagDataSource();
        await using var provider = new RecommendationCandidateProvider(source,
            NullLogger<RecommendationCandidateProvider>.Instance);
        var profile = RecommendationScorer.BuildProfile([], new Dictionary<int,
            IReadOnlyList<RecommendationFeature>>(), [], ["科幻"]);
        var round = new CandidateRound(profile, new HashSet<int>(), new(2026, 11, 12), TasteRanking.WithoutHistory());

        var first = await provider.GetNextWindowAsync(round, 30, CancellationToken.None);
        Assert.Equal(30, first.Count);
        round.Consume(first.Take(20).Select(item => item.Anime.ID));
        var second = await provider.GetNextWindowAsync(round, 30, CancellationToken.None);

        Assert.Equal(25, second.Count);
        Assert.DoesNotContain(second, item => first.Take(20)
            .Any(shown => shown.Anime.ID == item.Anime.ID));
        round.Consume(second.Select(item => item.Anime.ID));
        Assert.False(round.HasMore);
        Assert.Contains(40, source.RequestedOffsets);
    }

    [Fact]
    public async Task CandidateRound_FailedPageCanBeRetried()
    {
        var source = new PagedTagDataSource { FailSecondPageOnce = true };
        await using var provider = new RecommendationCandidateProvider(source,
            NullLogger<RecommendationCandidateProvider>.Instance);
        var profile = RecommendationScorer.BuildProfile([], new Dictionary<int,
            IReadOnlyList<RecommendationFeature>>(), [], ["科幻"]);
        var round = new CandidateRound(profile, new HashSet<int>(), new(2026, 11, 12), TasteRanking.WithoutHistory());

        var first = await provider.GetNextWindowAsync(round, 30, CancellationToken.None);
        Assert.Equal(20, first.Count);
        Assert.True(round.HasMore);
        round.Consume(first.Select(item => item.Anime.ID));

        var next = await provider.GetNextWindowAsync(round, 30, CancellationToken.None);
        Assert.Contains(next, item => item.Anime.ID == 21);
        Assert.True(source.RequestedOffsets.Count(offset => offset == 20) >= 2);
    }

    [Theory]
    [InlineData(5, "a", false, 2)]
    [InlineData(6, "a", false, 6)]
    [InlineData(6, "b", false, 2)]
    [InlineData(6, "a", true, 2)]
    public async Task RecentInterestRequiresSixComparableWorksBeforeLiftingALowerScore(
        int count, string platform, bool discovery, int lastPick)
    {
        var source = new PagedTagDataSource();
        await using var provider = new RecommendationCandidateProvider(source, NullLogger<RecommendationCandidateProvider>.Instance);
        var tag = new RecommendationFeatureProfile(new(RecommendationFeatureKind.Tag, "A", "A"), 2, null, []);
        var round = new CandidateRound([tag], new HashSet<int>(), new(2026, 11, 12), TasteRanking.WithoutHistory())
        {
            InitialFetchComplete = true,
        };
        for (int id = 1; id <= count; ++id)
        {
            var challenger = id == count;
            var work = new Anime(id, $"作品{id}", null, [], new(2026, 1, 1), null, "", 2026, 1,
                Score: challenger ? 7.95 : 8);
            round.Add(work, tag, discovery && challenger,
                new([], Votes: 100, Wishes: challenger ? 200 : 10, Platform: challenger ? platform : "a"));
        }

        var window = await provider.GetNextWindowAsync(round, 2, default);
        Assert.Equal([1, lastPick], window.Select(item => item.Anime.ID));
        Assert.Empty(source.RequestedOffsets);
    }

    [Theory]
    [InlineData(5, 6, 7, 8)]
    [InlineData(6, 1, 7, 8)]
    [InlineData(8, 1, 2, 3)]
    public async Task ReducedSummariesOnlyFillVacanciesInAShortWindow(int reducedCount, int first, int second, int third)
    {
        var source = new PagedTagDataSource();
        await using var provider = new RecommendationCandidateProvider(source, NullLogger<RecommendationCandidateProvider>.Instance);
        var tag = new RecommendationFeatureProfile(new(RecommendationFeatureKind.Tag, "A", "A"), 2, null, []);
        var reduce = new RecommendationFeatureProfile(new(RecommendationFeatureKind.Tag, "X", "减少"), 0, RecommendationAdjustment.Reduce, []);
        var round = new CandidateRound([tag, reduce], new HashSet<int>(), new(2026, 11, 12), TasteRanking.WithoutHistory())
        {
            InitialFetchComplete = true,
        };
        for (int id = 1; id <= 8; ++id)
        {
            var work = new Anime(id, $"作品{id}", null, [], new(2026, 1, 1), null, "", 2026, 1, Score: 9 - id * 0.1);
            round.Add(work, tag, summary: new(id <= reducedCount ? [reduce.Feature] : []));
        }

        var window = await provider.GetNextWindowAsync(round, 3, default);
        Assert.Equal([first, second, third], window.Select(item => item.Anime.ID));
        Assert.Empty(source.RequestedOffsets);
    }

    private sealed class PagedTagDataSource : StrictAnimeDataSource
    {
        private int _failed;
        public bool FailSecondPageOnce { get; init; }
        public System.Collections.Concurrent.ConcurrentBag<int> RequestedOffsets { get; } = [];

        public override Task<(List<Anime> Results, int Total)> SearchByTagAsync(string tag,
            int offset, string sort, CancellationToken ct,
            string? airDateFrom = null, string? airDateTo = null)
        {
            if (airDateFrom is null) return Task.FromResult((new List<Anime>(), 0));
            RequestedOffsets.Add(offset);
            if (FailSecondPageOnce && offset == 20
                && Interlocked.Exchange(ref _failed, 1) == 0)
                throw new HttpRequestException("Temporary failure");
            var items = Enumerable.Range(offset + 1, Math.Min(20, 45 - offset))
                .Select(id => new Anime(id, $"作品{id}", null, [],
                    new DateOnly(2026, 1, 1), null, string.Empty, 2026, 1,
                    Score: 8)).ToList();
            return Task.FromResult((items, 45));
        }

        public override Task<Anime?> GetAnimeDetailAsync(int id, CancellationToken ct)
            => Task.FromResult<Anime?>(new Anime(id, $"作品{id}", null, [], new DateOnly(2026, 1, 1), null, "", 2026, 1, Score: 8));
        public override Task<List<Tag>> GetTagsAsync(int id, CancellationToken ct)
            => Task.FromResult(new List<Tag>());
        public override Task<List<Studio>> GetStudioAsync(int id, CancellationToken ct)
            => Task.FromResult(new List<Studio>());
        public override Task<List<VoiceActor>> GetCVsAsync(int id, CancellationToken ct)
            => Task.FromResult(new List<VoiceActor>());
    }

    private sealed class PartialFeatureSource : StrictAnimeDataSource
    {
        public override Task<Anime?> GetAnimeDetailAsync(int id, CancellationToken ct)
            => id == 1 ? throw new HttpRequestException("补查标题失败") : base.GetAnimeDetailAsync(id, ct);

        public override Task<List<Tag>> GetTagsAsync(int id, CancellationToken ct) => id switch
        {
            1 => Task.FromResult<List<Tag>>([new(" Sci-Fi "), new("SCI-FI")]),
            2 => throw new HttpRequestException("标签暂不可用"),
            3 => Task.FromResult<List<Tag>>([new("  ")]),
            _ => base.GetTagsAsync(id, ct),
        };

        public override Task<List<Studio>> GetStudioAsync(int id, CancellationToken ct)
            => Task.FromResult<List<Studio>>([new(7, "制作方", null), new(7, "别名", null)]);

        public override Task<List<VoiceActor>> GetCVsAsync(int id, CancellationToken ct)
            => Task.FromResult<List<VoiceActor>>([new(7, "配音", null)]);
    }

    private sealed class ConcurrentFeatureDataSource : StrictAnimeDataSource
    {
        private readonly object _gate = new();
        private readonly TaskCompletionSource _fourInFlight = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _activeRequests;

        internal int MaximumConcurrency { get; private set; }
        internal Task FourInFlight => _fourInFlight.Task;
        internal void Release() => _release.TrySetResult();

        public override async Task<List<Tag>> GetTagsAsync(
            int animeID,
            CancellationToken ct)
        {
            await SimulateRequestAsync(ct);
            return [new Tag("科幻")];
        }

        public override async Task<List<Studio>> GetStudioAsync(
            int animeID,
            CancellationToken ct)
        {
            await SimulateRequestAsync(ct);
            return [new Studio(1, "测试制作方", null)];
        }

        public override async Task<List<VoiceActor>> GetCVsAsync(
            int animeID,
            CancellationToken ct)
        {
            await SimulateRequestAsync(ct);
            return [new VoiceActor(2, "测试声优", null)];
        }

        private async Task SimulateRequestAsync(CancellationToken token)
        {
            lock (_gate)
            {
                MaximumConcurrency = Math.Max(MaximumConcurrency, ++_activeRequests);
                if (_activeRequests == 4) _fourInFlight.TrySetResult();
            }
            try
            {
                await _release.Task.WaitAsync(token);
            }
            finally
            {
                lock (_gate) --_activeRequests;
            }
        }
    }

    private sealed class TagCandidateDataSource : StrictAnimeDataSource
    {
        public System.Collections.Concurrent.ConcurrentBag<string>
            SearchedTags { get; } = [];

        private static readonly Anime Candidate = new(
            100,
            "科幻候选",
            null,
            [],
            new DateOnly(2026, 1, 1),
            null,
            string.Empty,
            2026,
            1,
            Score: 8);

        public override Task<(List<Anime> Results, int Total)> SearchByTagAsync(
            string tag,
            int offset,
            string sort,
            CancellationToken ct,
            string? airDateFrom = null,
            string? airDateTo = null)
        {
            SearchedTags.Add(tag);
            return Task.FromResult((new List<Anime> { Candidate }, 1));
        }

        public override Task<Anime?> GetAnimeDetailAsync(
            int animeID,
            CancellationToken ct)
            => Task.FromResult<Anime?>(Candidate);

        public override Task<List<Tag>> GetTagsAsync(
            int animeID,
            CancellationToken ct)
            => Task.FromResult(new List<Tag>());

        public override Task<List<Studio>> GetStudioAsync(
            int animeID,
            CancellationToken ct)
            => Task.FromResult(new List<Studio>());

        public override Task<List<VoiceActor>> GetCVsAsync(
            int animeID,
            CancellationToken ct)
            => Task.FromResult(new List<VoiceActor>());
    }

    private sealed class DistinctTagCandidateDataSource : StrictAnimeDataSource
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<
            string,
            int> _tagIds = new(StringComparer.OrdinalIgnoreCase);
        private int _nextTagId;

        public override Task<(List<Anime> Results, int Total)> SearchByTagAsync(
            string tag,
            int offset,
            string sort,
            CancellationToken ct,
            string? airDateFrom = null,
            string? airDateTo = null)
        {
            var tagId = _tagIds.GetOrAdd(
                tag,
                _ => Interlocked.Increment(ref _nextTagId));
            var anime = Enumerable.Range(1, 10)
                .Select(index => new Anime(
                    tagId * 100 + index,
                    $"{tag}候选 {index}",
                    null,
                    [],
                    new DateOnly(2026, 1, 1),
                    null,
                    string.Empty,
                    2026,
                    1,
                    Score: 8))
                .ToList();
            return Task.FromResult((anime, anime.Count));
        }

        public override Task<Anime?> GetAnimeDetailAsync(
            int animeID,
            CancellationToken ct)
            => Task.FromResult<Anime?>(new Anime(
                animeID,
                $"候选 {animeID}",
                null,
                [],
                new DateOnly(2026, 1, 1),
                null,
                string.Empty,
                2026,
                1,
                Score: 8));

        public override Task<List<Tag>> GetTagsAsync(int animeID, CancellationToken ct)
            => Task.FromResult(new List<Tag>());

        public override Task<List<Studio>> GetStudioAsync(
            int animeID,
            CancellationToken ct)
            => Task.FromResult(new List<Studio>());

        public override Task<List<VoiceActor>> GetCVsAsync(
            int animeID,
            CancellationToken ct)
            => Task.FromResult(new List<VoiceActor>());
    }
}
