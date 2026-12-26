using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Xunit.Abstractions;

namespace AniMeido.Tests;

public sealed class RecommendationSeedProjectionPerformanceTests(ITestOutputHelper output) : IAsyncLifetime
{
    private const int SummaryLength = 8192;
    private const int WarmupRounds = 3;
    private const int MeasurementRounds = 5;
    private readonly PersonalDatabaseFixture _database = new();

    public Task InitializeAsync() => _database.InitializeAsync();
    public Task DisposeAsync() => _database.DisposeAsync();

    [Fact]
    [Trait("Category", "Performance")]
    public async Task LargeRatedHistoryAndFourThousandSummariesUseOneDeterministicWindow()
    {
        var sources = Enumerable.Range(1, 14).Select(i => new RecommendationFeatureProfile(
            new(i <= 6 ? RecommendationFeatureKind.Tag :
                i <= 9 ? RecommendationFeatureKind.Studio : RecommendationFeatureKind.VoiceActor, $"{i}", $"来源{i}"),
            1, null, [])).ToArray();
        var history = Enumerable.Range(1, 1280).Select(i => new TasteObservation(i,
            [sources[i % 6].Feature], Rating: i % 40 < 20 ? 6 : 8, PublicScore: 7, PremiereYear: 1980 + i % 40)).ToArray();
        var summaries = Enumerable.Range(2001, 4000).Select(i =>
            new Anime(i, RemoteTitle(i), null, [], null, null, "", 1980 + i % 47, 1, Score: 6 + i % 13 * 0.2)).ToArray();
        var source = new SeedCaptureSource();
        await using var provider = new RecommendationCandidateProvider(source, NullLogger<RecommendationCandidateProvider>.Instance);
        int[]? expected = null;
        var times = new List<double>();
        for (int i = 0; i < WarmupRounds + MeasurementRounds; i++)
        {
            source.ResetReads();
            var started = Stopwatch.GetTimestamp();
            var model = new PersonalTasteModel(history, DateTimeOffset.UnixEpoch);
            var round = provider.CreateRound(sources, new HashSet<int>(), new DateOnly(2026, 12, 1), model.Ranking);
            round.InitialFetchComplete = true;
            foreach (var summary in i % 2 == 0 ? summaries : summaries.Reverse())
                round.Add(summary, sources[summary.ID % sources.Length]);
            var window = await provider.GetNextWindowAsync(round, 30, default);
            var elapsed = Stopwatch.GetElapsedTime(started);
            if (i >= WarmupRounds) times.Add(elapsed.TotalMilliseconds);
            Assert.Equal(58, model.Ranking.Basis.PremiereEffects!.Count);
            Assert.Equal(30, source.DetailReads.Count);
            var result = window.Select(c => c.Anime.ID).ToArray();
            Assert.Equal(30, result.Distinct().Count());
            expected ??= result;
            Assert.Equal(expected, result);
        }
        output.WriteLine("1280 部评分历史、4000 部内存摘要，建模到补全 30 部中位 {0:F2} ms（无网络）。",
            times.Order().ElementAt(MeasurementRounds / 2));
    }

    [Theory]
    [InlineData(100)]
    [InlineData(1000)]
    [Trait("Category", "Performance")]
    public async Task Refresh_UsesTheLatestThirtyEqualWeightArchiveSeeds_AndReportsItsCost(int count)
    {
        await SeedArchivesAsync(count);
        var source = new SeedCaptureSource();
        await using var candidates = new RecommendationCandidateProvider(
            source, NullLogger<RecommendationCandidateProvider>.Instance);
        await using var recommendations = RecommendationTestServices.CreateService(_database.Factory, candidates);
        var expected = Enumerable.Range(count - 29, 30)
            .Select(id => new ExpectedSeed(id, ArchiveTitle(id), 3, 3,
                RecommendationEvidenceSource.PersonalRating))
            .ToArray();

        for (var round = 0; round < WarmupRounds; round++)
        {
            source.ResetReads();
            var generation = await recommendations.RefreshAsync(preferNewBatch: true);
            AssertSeeds(expected, source, generation);
            Assert.Empty(source.DetailReads);
        }

        var times = new double[MeasurementRounds];
        var allocations = new long[MeasurementRounds];
        for (var round = 0; round < MeasurementRounds; round++)
        {
            source.ResetReads();
            var beforeBytes = GC.GetTotalAllocatedBytes(precise: true);
            var started = Stopwatch.GetTimestamp();
            var generation = await recommendations.RefreshAsync(preferNewBatch: true);
            times[round] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            allocations[round] = GC.GetTotalAllocatedBytes(precise: true) - beforeBytes;

            AssertSeeds(expected, source, generation);
            Assert.Empty(source.DetailReads);
        }

        output.WriteLine(
            "Archives={0}; SummaryChars={1}; RatedArchives={0}; ExpectedSeeds=30; Warmups={2}; Measurements={3}",
            count, SummaryLength, WarmupRounds, MeasurementRounds);
        output.WriteLine("RefreshSamplesMs={0}",
            string.Join(",", times.Select(value => value.ToString("F3", CultureInfo.InvariantCulture))));
        output.WriteLine("ProcessAllocatedByteSamples={0}", string.Join(",", allocations));
        output.WriteLine("Refresh: MedianTotalMs={0:F3}; MedianProcessAllocatedBytes={1}",
            times.Order().ElementAt(MeasurementRounds / 2),
            allocations.Order().ElementAt(MeasurementRounds / 2));
        output.WriteLine(
            "Real public RefreshAsync(preferNewBatch: true), production schema, synthetic warm database, no network. "
            + "Each refresh checks all 30 unique-tag profile entries and seed reads. Setup and assertions excluded. "
            + "Run this class alone: allocation samples cover the whole process across async work and may include background noise. "
            + "This is service timing, not UI frame timing.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Refresh_PreservesRatingSignalsTitleFallbackAndSeedExclusions(bool configured)
    {
        await SeedControlArchivesAsync();
        var source = new SeedCaptureSource();
        await using var candidates = new RecommendationCandidateProvider(
            source, NullLogger<RecommendationCandidateProvider>.Instance);
        await using var recommendations = RecommendationTestServices.CreateService(_database.Factory, candidates);

        if (configured)
            await recommendations.Preferences.SetHabitsAsync(new(LikeFrom: 7.5, DislikeThrough: 3.5));
        var generation = await recommendations.RefreshAsync(preferNewBatch: true);

        // 未设置分界时，个人尺度来自 2.5、5.5、8.5、8.5、10。最后一部仅本地保留，
        // 参与分数比较但不会去查询；屏蔽作品连分布也不参与。
        AssertSeeds(configured ?
        [
            new ExpectedSeed(1, "档案标题1", 3, 3, RecommendationEvidenceSource.PersonalRating),
            new ExpectedSeed(2, "低分标题2", -3, -3, RecommendationEvidenceSource.PersonalRating),
            new ExpectedSeed(4, RemoteTitle(4), 1, 1, RecommendationEvidenceSource.Following),
            new ExpectedSeed(6, RemoteTitle(6), 3, 3, RecommendationEvidenceSource.PersonalRating),
        ] :
        [
            new ExpectedSeed(1, "档案标题1", 0.6, 0.6, RecommendationEvidenceSource.PersonalRating),
            new ExpectedSeed(2, "低分标题2", -2.4, -2.4, RecommendationEvidenceSource.PersonalRating),
            new ExpectedSeed(3, "中间标题3", -1.2, -1.2, RecommendationEvidenceSource.PersonalRating),
            new ExpectedSeed(4, RemoteTitle(4), 1, 1, RecommendationEvidenceSource.Following),
            new ExpectedSeed(6, RemoteTitle(6), 0.6, 0.6, RecommendationEvidenceSource.PersonalRating),
        ], source, generation);
        Assert.Equal(new[] { 4, 6 }, source.DetailReads.Order());
    }

    [Fact]
    public async Task LowPersonalRatingRemainsNegativeAfterCompletingTheWork()
    {
        await using (var connection = await _database.Factory.OpenAsync())
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO anime_archives(AnimeId, TitleSnapshot, PersonalRating, SummaryNote, CreatedAt, UpdatedAt)
                VALUES(1, '看完但不喜欢', 4, '', @at, @at);
                INSERT INTO tracking(AnimeId, Status, UpdatedAt) VALUES(1, @completed, @at);
                """;
            command.Parameters.AddWithValue("@at", "2026-11-11T00:00:00Z");
            command.Parameters.AddWithValue("@completed", (int)AnimeTrackingStatus.Completed);
            await command.ExecuteNonQueryAsync();
        }
        var source = new SeedCaptureSource();
        await using var candidates = new RecommendationCandidateProvider(source, NullLogger<RecommendationCandidateProvider>.Instance);
        await using var service = RecommendationTestServices.CreateService(_database.Factory, candidates);
        var result = await service.RefreshAsync();
        var feature = Assert.Single(Assert.IsType<RecommendationGeneration>(result).Profile);
        Assert.Equal(-1.5, feature.InferredScore);
        Assert.False(feature.IsActiveForRecommendation);
        Assert.Equal(RecommendationEvidenceSource.PersonalRating, Assert.Single(feature.Evidence).Source);
    }

    [Theory]
    [InlineData(AnimeTrackingStatus.Completed, 5d, -0.5, RecommendationEvidenceSource.PersonalRating)]
    [InlineData(AnimeTrackingStatus.Completed, 5.5, 0, RecommendationEvidenceSource.PersonalRating)]
    [InlineData(AnimeTrackingStatus.Completed, 6d, 0.5, RecommendationEvidenceSource.PersonalRating)]
    [InlineData(AnimeTrackingStatus.Completed, 8.5, 3, RecommendationEvidenceSource.PersonalRating)]
    [InlineData(AnimeTrackingStatus.Dropped, 10d, 4, RecommendationEvidenceSource.PersonalRating)]
    [InlineData(AnimeTrackingStatus.Dropped, 5.5, 0, RecommendationEvidenceSource.PersonalRating)]
    // 不想再看到这部，不等于不喜欢它的全部题材、制作方和声优。
    [InlineData(AnimeTrackingStatus.NotInterested, 10d, 0, RecommendationEvidenceSource.NotInterested)]
    [InlineData(AnimeTrackingStatus.NotInterested, 5.5, 0, RecommendationEvidenceSource.NotInterested)]
    [InlineData(AnimeTrackingStatus.NotInterested, 4d, 0, RecommendationEvidenceSource.NotInterested)]
    [InlineData(AnimeTrackingStatus.Completed, null, 2, RecommendationEvidenceSource.Completed)]
    [InlineData(AnimeTrackingStatus.Watching, null, 1.5, RecommendationEvidenceSource.Watching)]
    [InlineData(AnimeTrackingStatus.Following, null, 1, RecommendationEvidenceSource.Following)]
    [InlineData(AnimeTrackingStatus.PlanToWatch, null, 0.5, RecommendationEvidenceSource.PlanToWatch)]
    [InlineData(AnimeTrackingStatus.Dropped, null, 0, RecommendationEvidenceSource.Dropped)]
    public async Task ExplicitIntentWinsOverRepeatedBehavior(AnimeTrackingStatus status, double? rating,
        double expected, RecommendationEvidenceSource expectedSource)
    {
        await using (var connection = await _database.Factory.OpenAsync())
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO anime_archives(AnimeId, TitleSnapshot, PersonalRating, SummaryNote, CreatedAt, UpdatedAt)
                VALUES(1, '规则测试作品', @rating, '', @at, @at);
                INSERT INTO tracking(AnimeId, Status, UpdatedAt) VALUES(1, @status, @at);
                INSERT INTO browse_history(AnimeID, TitleSnapshot, LastViewedAt, ViewCount)
                VALUES(1, '规则测试作品', @at, 100);
                INSERT INTO anime_plans(AnimeId, TitleSnapshot, Priority, CreatedAt, UpdatedAt)
                VALUES(1, '规则测试作品', 2, @at, @at);
                INSERT INTO episode_progress(AnimeId, EpisodeNumber, PositionSeconds, DurationSeconds, IsCompleted, LastWatchedAt)
                VALUES(1, 1, 1200, 1200, 1, @at);
                """;
            command.Parameters.AddWithValue("@at", "2026-11-12T00:00:00Z");
            command.Parameters.AddWithValue("@rating", (object?)rating ?? DBNull.Value);
            command.Parameters.AddWithValue("@status", (int)status);
            await command.ExecuteNonQueryAsync();
        }
        var source = new SeedCaptureSource();
        await using var candidates = new RecommendationCandidateProvider(source, NullLogger<RecommendationCandidateProvider>.Instance);
        await using var service = RecommendationTestServices.CreateService(_database.Factory, candidates);
        var generation = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        if (expected == 0)
        {
            Assert.Empty(generation.Profile);
            Assert.Empty(source.FeatureReads);
        }
        else
        {
            var feature = Assert.Single(generation.Profile);
            Assert.Equal(expected, feature.InferredScore, 8);
            Assert.Equal(expectedSource, Assert.Single(feature.Evidence).Source);
        }
    }

    [Fact]
    public async Task Refresh_ClearingAndReplacingRatingReevaluatesTheSameCompletedWork()
    {
        var archive = new ArchiveService(_database.Factory);
        await new TrackingService(_database.Factory).SetStatusAsync(1, AnimeTrackingStatus.Completed);
        await using var candidates = new RecommendationCandidateProvider(
            new SeedCaptureSource(), NullLogger<RecommendationCandidateProvider>.Instance);
        await using var service = RecommendationTestServices.CreateService(_database.Factory, candidates);

        await archive.SetPersonalRatingAsync(1, "看完的作品", 2);
        var low = await RefreshSingleEvidenceAsync(service);
        Assert.Equal(RecommendationEvidenceSource.PersonalRating, low.Source);
        Assert.True(low.Contribution < 0);

        await archive.SetPersonalRatingAsync(1, "看完的作品", null);
        var cleared = await RefreshSingleEvidenceAsync(service);
        Assert.Equal(RecommendationEvidenceSource.Completed, cleared.Source);
        Assert.True(cleared.Contribution > 0);

        await archive.SetPersonalRatingAsync(1, "看完的作品", 9);
        var high = await RefreshSingleEvidenceAsync(service);
        Assert.Equal(RecommendationEvidenceSource.PersonalRating, high.Source);
        Assert.True(high.Contribution > 0);
    }

    [Fact]
    public async Task Refresh_BrowsingAndActivePlansKeepTheirOwnEvidenceSources()
    {
        await new BrowseHistoryService(_database.Factory).RecordAsync(1, "浏览过的作品");
        await new ActionCenterService(_database.Factory).UpsertPlanAsync(
            2, "计划中的作品", AnimePlanPriority.High, null, 0);
        await using var candidates = new RecommendationCandidateProvider(
            new SeedCaptureSource(), NullLogger<RecommendationCandidateProvider>.Instance);
        await using var service = RecommendationTestServices.CreateService(_database.Factory, candidates);

        var generation = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        var evidence = generation.Profile.SelectMany(feature => feature.Evidence)
            .ToDictionary(item => item.AnimeId, item => item.Source);

        Assert.Equal(2, evidence.Count);
        Assert.Equal(RecommendationEvidenceSource.Browsing, evidence[1]);
        Assert.Equal(RecommendationEvidenceSource.CatchUpPlan, evidence[2]);
    }

    [Fact]
    public async Task Refresh_HidingKeepsRatingEvidenceButBlockingExcludesTheWorkFromLearning()
    {
        var archive = new ArchiveService(_database.Factory);
        await archive.SetPersonalRatingAsync(1, "已评分的作品", 9);
        await new BrowseHistoryService(_database.Factory).RecordAsync(1, "已评分的作品");
        var source = new SeedCaptureSource();
        await using var candidates = new RecommendationCandidateProvider(
            source, NullLogger<RecommendationCandidateProvider>.Instance);
        await using var service = RecommendationTestServices.CreateService(_database.Factory, candidates);

        await service.HideAnimeAsync(1, "已评分的作品");
        var hidden = await RefreshSingleEvidenceAsync(service);
        Assert.Equal(RecommendationEvidenceSource.PersonalRating, hidden.Source);
        Assert.True(hidden.Contribution > 0);

        source.ResetReads();
        await new TrackingService(_database.Factory).SetStatusAsync(1, AnimeTrackingStatus.Blocked);
        var blocked = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Empty(blocked.Profile);
        Assert.Empty(source.FeatureReads);
        Assert.Equal(9d, (await archive.GetArchiveAsync(1))?.PersonalRating);
    }

    [Fact]
    public async Task Refresh_MakesRoomForDirectOpinionsWithinTheMetadataBudget()
    {
        var source = new SeedCaptureSource();
        await using var candidates = new RecommendationCandidateProvider(
            source, NullLogger<RecommendationCandidateProvider>.Instance);
        await using var service = RecommendationTestServices.CreateService(_database.Factory, candidates);
        var archive = new ArchiveService(_database.Factory);
        for (var id = 1; id <= 31; id++)
            await archive.SetPersonalRatingAsync(id, ArchiveTitle(id), 10);
        await service.Preferences.SetWorkAsync(32, new(WorkAttitude.Dislike));
        await service.Preferences.SetWorkAsync(1, new(WorkAttitude.Like));

        var generation = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());

        Assert.Equal(30, source.FeatureReads.Count);
        var direct = generation.Profile.SelectMany(item => item.Evidence)
            .Where(item => item.Source == RecommendationEvidenceSource.ExplicitAttitude)
            .ToDictionary(item => item.AnimeId);
        Assert.True(direct.TryGetValue(1, out var liked) && liked.Contribution > 0);
        Assert.True(direct.TryGetValue(32, out var rejected) && rejected.Contribution < 0);
    }

    [Fact]
    public async Task Refresh_ExplicitAttitudeAndOptOutOverrideAllSignalsBeforeFetchingMetadata()
    {
        var archive = new ArchiveService(_database.Factory);
        await new TrackingService(_database.Factory).SetStatusAsync(1, AnimeTrackingStatus.Completed);
        await new BrowseHistoryService(_database.Factory).RecordAsync(1, "仅喜欢角色");
        await archive.SetPersonalRatingAsync(1, "仅喜欢角色", 9);
        await archive.Preferences.SetHabitsAsync(new(CompletionHabit.UsuallyLike, 8, 4));
        await archive.Preferences.SetWorkAsync(1, new(WorkAttitude.Neutral));
        await archive.Preferences.SetWorkAsync(2, new(WorkAttitude.Like));
        var source = new SeedCaptureSource();
        await using var candidates = new RecommendationCandidateProvider(
            source, NullLogger<RecommendationCandidateProvider>.Instance);
        await using var service = RecommendationTestServices.CreateService(_database.Factory, candidates);

        var opinionOnly = await RefreshSingleEvidenceAsync(service);
        Assert.Equal(2, opinionOnly.AnimeId);
        Assert.Equal(RecommendationEvidenceSource.ExplicitAttitude, opinionOnly.Source);
        Assert.Equal(2, Assert.Single(source.FeatureReads));

        source.ResetReads();
        await archive.Preferences.SetWorkAsync(1, new(WorkAttitude.Dislike, true));
        await archive.Preferences.SetWorkAsync(2, default);
        Assert.Empty(Assert.IsType<RecommendationGeneration>(await service.RefreshAsync()).Profile);
        Assert.Empty(source.FeatureReads);
        Assert.Empty(source.DetailReads);

        await archive.Preferences.SetWorkAsync(1, default);
        var restored = await RefreshSingleEvidenceAsync(service);
        Assert.Equal(RecommendationEvidenceSource.PersonalRating, restored.Source);
        Assert.True(restored.Contribution > 0);
        Assert.Equal(9d, (await archive.GetArchiveAsync(1))?.PersonalRating);
    }

    private static async Task<RecommendationEvidence> RefreshSingleEvidenceAsync(RecommendationService service)
    {
        var generation = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        return Assert.Single(Assert.Single(generation.Profile).Evidence);
    }

    private async Task SeedArchivesAsync(int count)
    {
        using var connection = await _database.Factory.OpenAsync();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO anime_archives(AnimeId, TitleSnapshot, PersonalRating, SummaryNote, CreatedAt, UpdatedAt)
            VALUES(@id, @title, 8.5, @summary, @at, @at);
            """;
        var id = command.Parameters.AddWithValue("@id", 0);
        var title = command.Parameters.AddWithValue("@title", string.Empty);
        var at = command.Parameters.AddWithValue("@at", string.Empty);
        command.Parameters.AddWithValue("@summary", new string('文', SummaryLength));
        var first = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        for (var index = 1; index <= count; index++)
        {
            id.Value = index;
            title.Value = ArchiveTitle(index);
            at.Value = first.AddMinutes(index).ToString("O", CultureInfo.InvariantCulture);
            await command.ExecuteNonQueryAsync();
        }
        transaction.Commit();
    }

    private async Task SeedControlArchivesAsync()
    {
        using var connection = await _database.Factory.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO anime_archives(AnimeId, TitleSnapshot, PersonalRating, SummaryNote, CreatedAt, UpdatedAt)
            VALUES
                (1, '档案标题1', 8.5, '', @at, @at),
                (2, '低分标题2', 2.5, '', @at, @at),
                (3, '中间标题3', 5.5, '', @at, @at),
                (4, '', NULL, '', @at, @at),
                (5, '屏蔽标题5', 8.5, '', @at, @at),
                (6, '   ', 8.5, '', @at, @at),
                (7, '未评分标题7', NULL, '', @at, @at),
                (-1, '本地标题', 10.0, '', @at, @at);
            INSERT INTO tracking(AnimeId, Status, UpdatedAt)
            VALUES(1, @completed, @at), (4, @following, @at), (5, @blocked, @at);
            """;
        command.Parameters.AddWithValue("@at", "2026-10-29T12:00:00.0000000+00:00");
        command.Parameters.AddWithValue("@completed", (int)AnimeTrackingStatus.Completed);
        command.Parameters.AddWithValue("@following", (int)AnimeTrackingStatus.Following);
        command.Parameters.AddWithValue("@blocked", (int)AnimeTrackingStatus.Blocked);
        await command.ExecuteNonQueryAsync();
    }

    private static void AssertSeeds(
        IReadOnlyList<ExpectedSeed> expected,
        SeedCaptureSource source,
        RecommendationGeneration? generation)
    {
        Assert.NotNull(generation);
        Assert.Empty(generation.Snapshot.Items);
        Assert.Equal(expected.Count, generation.Profile.Count);
        Assert.Equal(expected.Select(item => item.AnimeId).Order(), source.FeatureReads.Order());
        foreach (var item in expected)
        {
            var profile = Assert.Single(generation.Profile, profile =>
                profile.Feature.Key == TagName(item.AnimeId).ToUpperInvariant());
            Assert.Equal(RecommendationFeatureKind.Tag, profile.Feature.Kind);
            Assert.Equal(TagName(item.AnimeId), profile.Feature.DisplayName);
            Assert.Equal(item.Weight, profile.InferredScore, 12);
            Assert.Equal(item.Weight, profile.EffectiveScore, 12);
            Assert.Null(profile.Adjustment);
            Assert.False(profile.IsSavedTag);
            var evidence = Assert.Single(profile.Evidence);
            Assert.Equal(item.AnimeId, evidence.AnimeId);
            Assert.Equal(item.Title, evidence.Title);
            Assert.Equal(item.Weight, evidence.Contribution, 12);
            Assert.Equal(item.Source, evidence.Source);
        }
    }

    private static string ArchiveTitle(int id) => FormattableString.Invariant($"档案作品{id:D4}");
    private static string RemoteTitle(int id) => FormattableString.Invariant($"远端标题{id:D4}");
    private static string TagName(int id) => FormattableString.Invariant($"seed-{id:D4}");

    private sealed record ExpectedSeed(
        int AnimeId,
        string Title,
        double Weight,
        double Contribution,
        RecommendationEvidenceSource Source);

    private sealed class SeedCaptureSource : IAnimeDataSource
    {
        internal ConcurrentQueue<int> FeatureReads { get; } = new();
        internal ConcurrentQueue<int> DetailReads { get; } = new();

        internal void ResetReads()
        {
            FeatureReads.Clear();
            DetailReads.Clear();
        }

        public Task<List<Tag>> GetTagsAsync(int animeID, CancellationToken ct)
        {
            FeatureReads.Enqueue(animeID);
            return Task.FromResult(new List<Tag> { new(TagName(animeID)) });
        }

        public Task<Anime?> GetAnimeDetailAsync(int animeID, CancellationToken ct)
        {
            DetailReads.Enqueue(animeID);
            return Task.FromResult<Anime?>(new Anime(
                animeID, RemoteTitle(animeID), null, [], null, null, string.Empty, 2026, 1));
        }

        public Task<List<Studio>> GetStudioAsync(int animeID, CancellationToken ct)
            => Task.FromResult(new List<Studio>());
        public Task<List<VoiceActor>> GetCVsAsync(int animeID, CancellationToken ct)
            => Task.FromResult(new List<VoiceActor>());
        public Task<(List<Anime> Results, int Total)> SearchByTagAsync(
            string tag, int offset, string sort, CancellationToken ct,
            string? airDateFrom = null, string? airDateTo = null)
            => Task.FromResult<(List<Anime>, int)>(([], 0));
        public Task<List<Anime>> GetAnimeBySeasonAsync(int year, Season season, CancellationToken ct)
            => Task.FromResult(new List<Anime>());
        public Task<List<Anime>> GetCurrentBroadcastScheduleAsync(CancellationToken ct)
            => throw new NotSupportedException();
        public Task<List<CharacterRole>> GetCharacterRolesAsync(int animeID, CancellationToken ct)
            => throw new NotSupportedException();
        public Task<List<PersonWork>> GetPersonWorksAsync(int personId, CancellationToken ct)
            => throw new NotSupportedException();
        public Task<(List<Anime> Results, int Total, int NextOffset)> SearchByKeywordAsync(
            string keyword, int offset, CancellationToken ct)
            => throw new NotSupportedException();
    }
}
