using System.Collections.Concurrent;
using System.Globalization;
using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Exceptions;
using AniMeido.Plugin.Base.Models;
using Microsoft.Extensions.Logging;

namespace AniMeido.Plugin.Base.Services
{
    public enum TodayThemeRowKind
    {
        /// <summary>只能打开详情。</summary>
        None,
        /// <summary>补番 · 关注（可再点一次取消）。</summary>
        Mark,
        /// <summary>评分：打开档案馆里这部作品。</summary>
        Rate,
        /// <summary>看完了 · 弃番。</summary>
        Finish,
    }

    /// <param name="ExcludedAnimeId">放送日历今日一抽当天抽中的作品，不再列出。</param>
    internal sealed record TodayThemeContext(
        DateOnly Date,
        IReadOnlyDictionary<int, AnimeTrackingStatus> Statuses,
        int? ExcludedAnimeId)
    {
        /// <summary>每部作品最近一次标记变化的时间；解析不了的没有。</summary>
        public IReadOnlyDictionary<int, DateTimeOffset> UpdatedAt { get; init; } =
            new Dictionary<int, DateTimeOffset>();
    }

    /// <param name="Meta">形态、年份等。</param>
    /// <param name="Note">这部作品为什么出现，例如“停了 41 天”；可为空。</param>
    internal sealed record TodayThemeCandidate(
        Anime Anime,
        string Meta,
        string Note = "");

    /// <summary>统计偏爱题材用的作品。</summary>
    /// <param name="FromHighRatings">来自你打了高分的作品；为 false 时是最近看完的作品。</param>
    internal sealed record TodayGenreSample(IReadOnlyList<int> AnimeIds, bool FromHighRatings,
        bool IncludesExplicitLikes = false);

    /// <param name="Caption">标题下方说明这批作品是怎么来的。</param>
    /// <param name="Candidates">候选，换一批时在其中翻页。</param>
    /// <param name="ShuffleByDate">按日期打乱候选顺序；为 false 时保持给出的顺序。</param>
    internal sealed record TodayThemeContent(
        string Caption,
        IReadOnlyList<TodayThemeCandidate> Candidates,
        TodayThemeRowKind RowKind,
        bool ShuffleByDate = true);

    /// <summary>
    /// 为今天页“今日主题”取候选。返回 null 表示这个主题今天没有足够的内容，由调用方改用替补；
    /// 网络或解析失败直接抛出，由调用方显示重试。
    /// </summary>
    internal sealed class TodayThemeService(
        IAnimeDataSource dataSource,
        TrackingService tracking,
        BrowseHistoryService browseHistory,
        ArchiveService archive,
        ActionCenterService actionCenter,
        ILogger logger)
    {
        private readonly ILogger _logger = logger;

        // 高分类主题只在评分最高的这些作品里轮换，换一批时在其中翻页。
        internal const int PoolSize = 36;
        // 本地主题要逐部补作品详情（有缓存），候选少取一些。
        internal const int LocalPoolSize = 12;
        // “你看过好几次的”至少要有这么多部才显示，否则当天改用替补。
        internal const int MinRevisitedCount = 2;
        // 超过这么多天没有动静，算作搁置。
        internal const int StalledDays = 30;
        // “一年前的今天”取前后这么多天。
        internal const int OneYearAgoWindowDays = 7;
        // “你偏爱的题材”最多从这么多部看完的作品里统计标签。
        internal const int GenreSeedCount = 20;
        // 打了高分的作品至少这么多部，才只按它们统计；否则用最近看完的作品。
        internal const int MinHighRatedSeeds = 3;
        // “同一家制作公司”从评分最高的这么多部里按日期挑一部出发。
        internal const int StudioSeedCount = 5;
        // 每部出发作品最多看它的前几家公司，找出负责动画制作的那一家。
        internal const int StudioCandidatesPerSeed = 3;
        // 个人评分达到这个分数才算“评分高”。
        internal const double HighRating = 8;

        // 统计偏爱的题材时不算改编来源：几乎每部作品都有，统计出来没有意义。
        private static readonly HashSet<string> GenreCatalog = new(
            RecommendationTagCatalog.Tags.Where(tag => tag is not ("原创" or "漫画改" or "小说改")),
            StringComparer.OrdinalIgnoreCase);

        internal static void ResetSessionCache() => TodayThemeCache.ResetSession();

        public async Task<TodayThemeContent?> BuildAsync(
            TodayThemeKind kind,
            TodayThemeContext context,
            CancellationToken ct)
        {
            // 个人记录每次重算；纯资料主题共享当天候选，展示时仍应用最新标记。
            var cacheable = !TodayThemeCatalog.UsesPersonalData(kind);
            var scope = TodayThemeCache.For(dataSource, context.Date);
            if (cacheable && scope.FindContent(kind) is { } cached)
                return cached;

            var content = await BuildContentAsync(kind, context, ct);
            ct.ThrowIfCancellationRequested();
            if (cacheable && content is not null)
                scope.StoreContent(kind, content);

            return content;
        }

        private async Task<TodayThemeContent?> BuildContentAsync(
            TodayThemeKind kind,
            TodayThemeContext context,
            CancellationToken ct)
        {
            switch (kind)
            {
                case TodayThemeKind.LastSeasonTop:
                {
                    var (year, season) = PreviousSeason(SeasonOf(context.Date));
                    return await BuildSeasonAsync(year, season, context, ct);
                }

                case TodayThemeKind.OneYearAgoSeason:
                {
                    var (year, season) = SeasonOf(context.Date);
                    return await BuildSeasonAsync(year - 1, season, context, ct);
                }

                case TodayThemeKind.Movies:
                    return await BuildMoviesAsync(context, ct);

                case TodayThemeKind.RevisitedBrowse:
                    return await BuildRevisitedAsync(context, ct);

                case TodayThemeKind.UnratedThisSeason:
                    return await BuildUnratedAsync(context, ct);

                case TodayThemeKind.OneYearAgoToday:
                    return await BuildOneYearAgoTodayAsync(context, ct);

                case TodayThemeKind.Stalled:
                    return await BuildStalledAsync(context, ct);

                case TodayThemeKind.FavoriteGenre:
                    return await BuildFavoriteGenreAsync(context, ct);

                case TodayThemeKind.SameStudio:
                    return await BuildSameStudioAsync(context, ct);

                default:
                    return null;
            }
        }

        private async Task<TodayThemeContent?> BuildSeasonAsync(
            int year,
            Season season,
            TodayThemeContext context,
            CancellationToken ct)
        {
            var items = await dataSource.GetAnimeBySeasonAsync(year, season, ct);
            var ranked = RankUnmarked(items, context);
            return ranked.Count == 0
                ? null
                : new TodayThemeContent(
                    $"{year} 年{SeasonName(season)} · 你还没标记的 · 综合评分",
                    ranked.Select(anime => new TodayThemeCandidate(anime, BuildMeta(anime))).ToList(),
                    TodayThemeRowKind.Mark);
        }

        private async Task<TodayThemeContent?> BuildMoviesAsync(
            TodayThemeContext context,
            CancellationToken ct)
        {
            var (items, _) = await dataSource.SearchByTagAsync("剧场版", 0, "rank", ct);
            // 搜索结果按标签匹配，形态未知的也保留；明确是其他形态的去掉。
            var movies = items.Where(anime => anime.MediaFormat
                is AnimeMediaFormat.Movie
                or AnimeMediaFormat.Unknown);
            var ranked = RankUnmarked(movies, context);
            return ranked.Count == 0
                ? null
                : new TodayThemeContent(
                    "评分较高 · 你还没标记的剧场版",
                    ranked.Select(anime => new TodayThemeCandidate(anime, BuildMeta(anime))).ToList(),
                    TodayThemeRowKind.Mark);
        }

        /// <summary>有评分、没有任何标记（含屏蔽）、不是今日一抽那部的作品，按评分从高到低取前若干部。</summary>
        internal static IReadOnlyList<Anime> RankUnmarked(
            IEnumerable<Anime> items,
            TodayThemeContext context)
            => items
                .DistinctBy(anime => anime.ID)
                .Where(anime => anime.Score is > 0
                    && context.Statuses.GetValueOrDefault(anime.ID) == AnimeTrackingStatus.None
                    && anime.ID != context.ExcludedAnimeId)
                .OrderByDescending(anime => anime.Score)
                .ThenBy(anime => anime.ID)
                .Take(PoolSize)
                .ToList();

        private async Task<TodayThemeContent?> BuildRevisitedAsync(
            TodayThemeContext context,
            CancellationToken ct)
        {
            var history = await browseHistory.GetHistoryAsync(200, ct);
            var picked = SelectRevisited(history, context);
            if (picked.Count < MinRevisitedCount)
                return null;

            var anime = await ResolveAsync(picked.Select(item => (item.AnimeId, item.Title)).ToList(), ct);
            return new TodayThemeContent(
                "浏览过两次以上、还没有标记的作品 · 最近看过的在前",
                picked.Select(item => new TodayThemeCandidate(
                        anime[item.AnimeId],
                        BuildMeta(anime[item.AnimeId]),
                        $"看过 {item.ViewCount} 次 · 上次 {item.LastViewed.ToLocalTime():M月d日}"))
                    .ToList(),
                TodayThemeRowKind.Mark,
                ShuffleByDate: false);
        }

        /// <summary>浏览过两次以上、没有任何标记、不是今日一抽那部的作品，最近看过的在前。</summary>
        internal static IReadOnlyList<(int AnimeId, string? Title, DateTime LastViewed, int ViewCount)> SelectRevisited(
            IEnumerable<(int AnimeId, string? Title, DateTime LastViewed, int ViewCount)> history,
            TodayThemeContext context)
            => history
                .Where(item => item.ViewCount >= 2
                    && context.Statuses.GetValueOrDefault(item.AnimeId) == AnimeTrackingStatus.None
                    && item.AnimeId != context.ExcludedAnimeId)
                .DistinctBy(item => item.AnimeId)
                .OrderByDescending(item => item.LastViewed)
                .Take(LocalPoolSize)
                .ToList();

        private async Task<TodayThemeContent?> BuildUnratedAsync(
            TodayThemeContext context,
            CancellationToken ct)
        {
            var (year, season) = SeasonOf(context.Date);
            var seasonAnime = await dataSource.GetAnimeBySeasonAsync(year, season, ct);
            var rated = (await archive.GetPersonalRatingsAsync(ct)).Keys.ToHashSet();
            var progress = await actionCenter.GetProgressAsync(ct);
            var picked = SelectUnrated(seasonAnime, context, rated);
            return picked.Count == 0
                ? null
                : new TodayThemeContent(
                    $"{year} 年{SeasonName(season)} · 你看完或正在追、还没打分的",
                    picked.Select(anime => new TodayThemeCandidate(
                            anime,
                            JoinParts(FormatText(anime.MediaFormat), DescribeProgress(anime.ID, context, progress))))
                        .ToList(),
                    TodayThemeRowKind.Rate,
                    ShuffleByDate: false);
        }

        /// <summary>本季作品里已看完或追番中、还没有个人评分的；看完的在前，各自按最近标记排列。</summary>
        internal static IReadOnlyList<Anime> SelectUnrated(
            IEnumerable<Anime> seasonAnime,
            TodayThemeContext context,
            IReadOnlySet<int> rated)
            => seasonAnime
                .DistinctBy(anime => anime.ID)
                .Where(anime => context.Statuses.GetValueOrDefault(anime.ID)
                        is AnimeTrackingStatus.Completed or AnimeTrackingStatus.Watching
                    && !rated.Contains(anime.ID))
                .OrderBy(anime => context.Statuses[anime.ID] == AnimeTrackingStatus.Completed ? 0 : 1)
                .ThenByDescending(anime => context.UpdatedAt.GetValueOrDefault(anime.ID))
                .Take(LocalPoolSize)
                .ToList();

        private async Task<TodayThemeContent?> BuildOneYearAgoTodayAsync(
            TodayThemeContext context,
            CancellationToken ct)
        {
            var events = await tracking.GetTrackingEventsAsync(ct);
            var picked = SelectOneYearAgo(events, context);
            if (picked.Count == 0)
                return null;

            var anime = await ResolveAsync(picked.Select(item => (item.AnimeId, (string?)null)).ToList(), ct);
            var center = context.Date.AddYears(-1);
            var from = center.AddDays(-OneYearAgoWindowDays);
            var to = center.AddDays(OneYearAgoWindowDays);
            return new TodayThemeContent(
                $"{from:yyyy 年 M 月 d 日} – {to:M 月 d 日} · 你当时的标记",
                picked.Select(item => new TodayThemeCandidate(
                        anime[item.AnimeId],
                        BuildMeta(anime[item.AnimeId]),
                        $"{item.ChangedAt.ToLocalTime():yyyy/M/d} · {DescribeEvent(item.NewStatus)}"))
                    .ToList(),
                TodayThemeRowKind.None,
                ShuffleByDate: false);
        }

        /// <summary>
        /// 一年前前后几天里变成追番、看完或补番的作品，每部取那几天里最近的一次；
        /// 现在已屏蔽的不列出。按当时的时间排列。
        /// </summary>
        internal static IReadOnlyList<(int AnimeId, AnimeTrackingStatus NewStatus, DateTimeOffset ChangedAt)> SelectOneYearAgo(
            IEnumerable<(int AnimeId, AnimeTrackingStatus NewStatus, DateTimeOffset ChangedAt)> events,
            TodayThemeContext context)
        {
            var center = context.Date.AddYears(-1);
            var from = center.AddDays(-OneYearAgoWindowDays);
            var to = center.AddDays(OneYearAgoWindowDays);
            return events
                .Where(item => item.NewStatus
                        is AnimeTrackingStatus.Watching
                        or AnimeTrackingStatus.Completed
                        or AnimeTrackingStatus.PlanToWatch
                    && DateOnly.FromDateTime(item.ChangedAt.ToLocalTime().DateTime) is var day
                    && day >= from
                    && day <= to
                    && context.Statuses.GetValueOrDefault(item.AnimeId) != AnimeTrackingStatus.Blocked)
                .GroupBy(item => item.AnimeId)
                .Select(group => group.MaxBy(item => item.ChangedAt))
                .OrderBy(item => item.ChangedAt)
                .Take(LocalPoolSize)
                .ToList();
        }

        private async Task<TodayThemeContent?> BuildStalledAsync(
            TodayThemeContext context,
            CancellationToken ct)
        {
            var progress = await actionCenter.GetProgressAsync(ct);
            // 补番计划里还没开始的已经列在右边，这里不重复。
            var pendingPlans = (await actionCenter.GetPlansAsync(cancellationToken: ct))
                .Select(plan => plan.AnimeId)
                .ToHashSet();
            var picked = SelectStalled(context, progress, pendingPlans, DateTimeOffset.Now);
            if (picked.Count == 0)
                return null;

            var anime = await ResolveAsync(picked.Select(item => (item.AnimeId, (string?)null)).ToList(), ct);
            return new TodayThemeContent(
                $"追番中或补番中、超过 {StalledDays} 天没有动静的 · 停得最久的在前",
                picked.Select(item => new TodayThemeCandidate(
                        anime[item.AnimeId],
                        JoinParts(FormatText(anime[item.AnimeId].MediaFormat), DescribeProgress(item.AnimeId, context, progress)),
                        $"停了 {item.Days} 天"))
                    .ToList(),
                TodayThemeRowKind.Finish,
                ShuffleByDate: false);
        }

        /// <summary>
        /// 追番中或补番中、最后一次标记变化与最后一次播放都在 <see cref="StalledDays"/> 天前的作品；
        /// 两个时间都不知道的跳过。停得最久的在前。
        /// </summary>
        internal static IReadOnlyList<(int AnimeId, int Days)> SelectStalled(
            TodayThemeContext context,
            IReadOnlyDictionary<int, AnimeProgressSnapshot> progress,
            IReadOnlySet<int> pendingPlans,
            DateTimeOffset now)
            => context.Statuses
                .Where(pair => pair.Value is AnimeTrackingStatus.Watching or AnimeTrackingStatus.PlanToWatch
                    && !pendingPlans.Contains(pair.Key))
                .Select(pair => (AnimeId: pair.Key, Last: LastActivity(pair.Key, context, progress)))
                .Where(item => item.Last is not null)
                .Select(item => (item.AnimeId, Days: (int)(now - item.Last!.Value).TotalDays))
                .Where(item => item.Days >= StalledDays)
                .OrderByDescending(item => item.Days)
                .ThenBy(item => item.AnimeId)
                .Take(LocalPoolSize)
                .ToList();

        private static DateTimeOffset? LastActivity(
            int animeId,
            TodayThemeContext context,
            IReadOnlyDictionary<int, AnimeProgressSnapshot> progress)
        {
            DateTimeOffset? marked = context.UpdatedAt.TryGetValue(animeId, out var updatedAt) ? updatedAt : null;
            DateTimeOffset? watched = progress.TryGetValue(animeId, out var item) ? item.LastWatchedAt : null;
            return marked is null ? watched
                : watched is null ? marked
                : marked > watched ? marked : watched;
        }

        private async Task<TodayThemeContent?> BuildFavoriteGenreAsync(
            TodayThemeContext context,
            CancellationToken ct)
        {
            var ratings = await archive.GetPersonalRatingsAsync(ct);
            var choices = await archive.Preferences.ReadAsync(ct);
            var sample = SelectGenreSeeds(context, ratings, choices);
            if (sample.AnimeIds.Count == 0)
                return null;
            var (hidden, reduced) = await archive.Preferences.ReadDiscoveryControlsAsync(RecommendationFeatureKind.Tag, ct);

            // 标签有 7 天缓存；单部失败只少统计这一部。
            var tagLists = new ConcurrentBag<IReadOnlyList<string>>();
            await Parallel.ForEachAsync(
                sample.AnimeIds,
                new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 4 },
                async (animeId, token) =>
                {
                    try
                    {
                        var tags = await dataSource.GetTagsAsync(animeId, token);
                        tagLists.Add(tags.Where(tag => !reduced.Contains(RecommendationCandidateProvider.NormalizeTag(tag.Name)))
                            .Select(tag => tag.Name).ToList());
                    }
                    catch (Exception ex) when (
                        ex is HttpRequestException
                        or MetadataServiceException
                        or InvalidOperationException
                        or System.Text.Json.JsonException
                        or TaskCanceledException)
                    {
                        if (ex is OperationCanceledException && token.IsCancellationRequested)
                            throw;

                        if (!token.IsCancellationRequested && ex is not MetadataServiceException { IsRateLimited: true })
                            _logger.LogWarning(ex, "今日主题作品 {AnimeId} 的标签读取失败，跳过该样本。", animeId);
                    }
                });

            if (PickFavoriteGenre(tagLists) is not { } genre)
                return null;

            var candidates = await SearchGenreAsync(genre, context.Date, ct);
            var excluded = ExcludedFromDiscovery(context, choices, ratings.Keys, hidden);
            var ranked = RankUnmarked(candidates.Where(anime => !excluded.Contains(anime.ID)), context);
            return ranked.Count == 0
                ? null
                : new TodayThemeContent(
                    $"{DescribeGenreSample(sample)}，最常见的题材是“{genre}” · 你还没标记的高分作品",
                    ranked.Select(anime => new TodayThemeCandidate(anime, BuildMeta(anime))).ToList(),
                    TodayThemeRowKind.Mark);
        }

        /// <summary>说明这个题材是从哪些作品里统计出来的。</summary>
        internal static string DescribeGenreSample(TodayGenreSample sample)
            => sample.IncludesExplicitLikes
                ? $"根据你的偏好选出的 {sample.AnimeIds.Count} 部参考作品里"
                : sample.FromHighRatings
                ? $"你打了 {HighRating:0} 分以上的 {sample.AnimeIds.Count} 部作品里"
                : $"你最近看完的 {sample.AnimeIds.Count} 部作品里";

        private async Task<IReadOnlyList<Anime>> SearchGenreAsync(
            string genre,
            DateOnly date,
            CancellationToken ct)
        {
            var scope = TodayThemeCache.For(dataSource, date);
            if (scope.FindGenre(genre) is { } cached)
                return cached;

            var (items, _) = await dataSource.SearchByTagAsync(genre, 0, "rank", ct);
            ct.ThrowIfCancellationRequested();
            scope.StoreGenre(genre, items);

            return items;
        }

        private static IReadOnlyDictionary<double, double>? RatingPositions(TodayThemeContext context,
            IEnumerable<(int Id, double Score)> ratings, PreferenceSnapshot? choices)
        {
            if (choices?.Habits.LikeFrom is not null || choices?.Habits.DislikeThrough is not null)
                return null;
            return PersonalTasteModel.RatingPositions(ratings.Select(item => new TasteObservation(
                item.Id, [], choices?.Works.GetValueOrDefault(item.Id) ?? default,
                context.Statuses.GetValueOrDefault(item.Id), item.Score)));
        }

        /// <summary>明确喜欢无需看完。高分专题按指定分界取材，普通看完样本使用个人尺度。</summary>
        internal static TodayGenreSample SelectGenreSeeds(
            TodayThemeContext context,
            IReadOnlyDictionary<int, double> ratings, PreferenceSnapshot? choices = null)
        {
            IEnumerable<int> ids = context.Statuses.Where(pair => pair.Value == AnimeTrackingStatus.Completed)
                .Select(pair => pair.Key).ToArray();
            double completionWeight = choices is null ? 2 : WorkPreferenceEvaluator.CompletionWeight(ids, choices.Works);
            var positions = RatingPositions(context, ratings.Select(p => (p.Key, p.Value)), choices);
            if (choices is not null)
                ids = ids.Union(choices.Works.Where(x => x.Value.Attitude == WorkAttitude.Like).Select(x => x.Key));

            var eligible = new List<int>();
            var high = new List<int>();
            var explicitLikes = new HashSet<int>();
            foreach (var id in ids)
            {
                var work = choices?.Works.GetValueOrDefault(id) ?? default;
                double? rating = ratings.TryGetValue(id, out var score) ? score : null;
                var status = context.Statuses.GetValueOrDefault(id);
                var habits = choices?.Habits ?? default;
                var evaluated = WorkPreferenceEvaluator.Evaluate(status, rating, habits, work,
                    completionWeight: completionWeight, positions: positions);
                if (evaluated.Signal is { Weight: > 0 }) eligible.Add(id);
                if (work.Attitude == WorkAttitude.Like && evaluated.Signal is not null)
                {
                    explicitLikes.Add(id);
                    high.Add(id);
                }
                else if (rating >= (habits.LikeFrom ?? HighRating)
                    && WorkPreferenceEvaluator.Evaluate(status, rating, habits, work).Signal is { Weight: > 0 })
                {
                    high.Add(id);
                }
            }
            var useHigh = high.Count >= MinHighRatedSeeds;
            var selected = (useHigh ? high : eligible)
                .OrderByDescending(explicitLikes.Contains)
                .ThenByDescending(id => context.UpdatedAt.GetValueOrDefault(id))
                .ThenBy(id => id).Take(GenreSeedCount).ToArray();
            return new TodayGenreSample(selected, useHigh, selected.Any(explicitLikes.Contains) ||
                (useHigh && choices?.Habits.LikeFrom.HasValue == true));
        }

        /// <summary>
        /// 每部作品的标签里，题材目录中的每个题材只算一次；出现最多的就是常看题材，
        /// 相同时按目录顺序。一个都没有时返回 null。
        /// </summary>
        internal static string? PickFavoriteGenre(IEnumerable<IReadOnlyList<string>> tagsPerAnime)
        {
            var catalogOrder = RecommendationTagCatalog.Tags
                .Select((tag, index) => (tag, index))
                .ToDictionary(item => item.tag, item => item.index, StringComparer.OrdinalIgnoreCase);
            return tagsPerAnime
                .SelectMany(tags => tags
                    .Select(tag => tag?.Trim() ?? "")
                    .Where(GenreCatalog.Contains)
                    .Distinct(StringComparer.OrdinalIgnoreCase))
                .GroupBy(tag => tag, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(group => group.Count())
                .ThenBy(group => catalogOrder[group.Key])
                .Select(group => catalogOrder.Keys.First(key => string.Equals(key, group.Key, StringComparison.OrdinalIgnoreCase)))
                .FirstOrDefault();
        }

        private async Task<TodayThemeContent?> BuildSameStudioAsync(
            TodayThemeContext context,
            CancellationToken ct)
        {
            var choices = await archive.Preferences.ReadAsync(ct);
            var rated = await ReadArchiveThemeSeedsAsync(ct);
            var ratedIds = rated.Select(item => item.AnimeId).ToHashSet();
            var positions = RatingPositions(context, rated.Select(r => (r.AnimeId, r.PersonalRating)), choices);
            var unscoredLikes = choices.Works.Where(pair => pair.Value.Attitude == WorkAttitude.Like &&
                    !ratedIds.Contains(pair.Key))
                .Select(pair => (AnimeId: pair.Key, TitleSnapshot: "", PersonalRating: (double?)null,
                    UpdatedAt: DateTimeOffset.MinValue));
            var seeds = rated.Select(r => (r.AnimeId, r.TitleSnapshot, PersonalRating: (double?)r.PersonalRating, r.UpdatedAt))
                .Concat(unscoredLikes)
                .Where(item => WorkPreferenceEvaluator.Evaluate(context.Statuses.GetValueOrDefault(item.AnimeId),
                    item.PersonalRating, choices.Habits, choices.Works.GetValueOrDefault(item.AnimeId),
                    positions: positions).Signal is { Weight: > 0 })
                .OrderByDescending(item => choices.Works.GetValueOrDefault(item.AnimeId).Attitude == WorkAttitude.Like)
                .ThenByDescending(item => item.PersonalRating)
                .ThenByDescending(item => item.UpdatedAt)
                .Take(StudioSeedCount)
                .ToDictionary(item => item.AnimeId);
            if (seeds.Count == 0) return null;
            var (hidden, reduced) = await archive.Preferences.ReadDiscoveryControlsAsync(RecommendationFeatureKind.Studio, ct);
            var excluded = ExcludedFromDiscovery(context, choices, ratedIds, hidden);

            // 按日期挑出发作品；这一部找不到制作公司或没有可列的作品时换下一部。
            foreach (var seedId in StableShuffle.ByDate(seeds.Keys, context.Date))
            {
                var seed = seeds[seedId];
                foreach (var studio in (await dataSource.GetStudioAsync(seedId, ct)).Take(StudioCandidatesPerSeed))
                {
                    if (reduced.Contains(studio.ID.ToString(CultureInfo.InvariantCulture))) continue;
                    // 制作人员里的公司还包括出版社、发行商，只认在这部作品里负责动画制作的那一家。
                    var works = PersonalAnimeDataSource.GetMetadataSource(dataSource) is { } metadata
                        ? await metadata.GetStudioWorksAsync(studio.ID, ct)
                        : await dataSource.GetPersonWorksAsync(studio.ID, ct);
                    if (works.FirstOrDefault(work => work.ID == seedId && IsAnimationProduction(work.Staff)) is not { } origin)
                        continue;

                    var picked = SelectStudioWorks(works.Where(work => !excluded.Contains(work.ID)), seedId, context);
                    if (picked.Count == 0)
                        break;

                    // 本地 Archive 的人物作品已带评分，不必再查详情；
                    // 走在线接口时没有评分，只补缺的那几部。
                    var missing = picked.Where(work => work.Score is null).ToList();
                    var resolved = missing.Count == 0
                        ? new Dictionary<int, Anime>()
                        : await ResolveAsync(missing.Select(work => (work.ID, (string?)work.Title)).ToList(), ct);
                    var title = string.IsNullOrWhiteSpace(seed.TitleSnapshot) ? origin.Title : seed.TitleSnapshot;
                    var reason = choices.Works.GetValueOrDefault(seedId).Attitude == WorkAttitude.Like
                        ? "你喜欢的" : $"你打了 {seed.PersonalRating!.Value.ToString("0.#", CultureInfo.InvariantCulture)} 分的";
                    return new TodayThemeContent(
                        $"{reason}《{title}》出自 {studio.Name} · 你还没标记的",
                        picked
                            .Select(work => resolved.GetValueOrDefault(work.ID) ?? FromPersonWork(work))
                            .OrderByDescending(item => item.Score ?? 0)
                            .Select(item => new TodayThemeCandidate(item, BuildMeta(item)))
                            .ToList(),
                        TodayThemeRowKind.Mark,
                        ShuffleByDate: false);
                }
            }

            return null;
        }

        private HashSet<int> ExcludedFromDiscovery(TodayThemeContext context, PreferenceSnapshot choices,
            IEnumerable<int> rated, HashSet<int> hidden)
        {
            hidden.UnionWith(rated);
            hidden.UnionWith(choices.Works.Where(p => p.Value.Attitude.HasValue).Select(p => p.Key));
            hidden.UnionWith(context.Statuses.Where(pair => pair.Value != AnimeTrackingStatus.None).Select(pair => pair.Key));
            return PersonalAnimeDataSource.GetMetadataSource(dataSource)?.ExpandKnownMergedIds(hidden) ?? hidden;
        }

        /// <summary>人物作品已带评分时直接用它，不再查详情；形态未知，说明只显示年份。</summary>
        internal static Anime FromPersonWork(PersonWork work)
            => new(
                work.ID,
                work.Title,
                null,
                [],
                work.AirDate,
                work.CoverURL,
                string.Empty,
                work.AirDate?.Year ?? 0,
                work.AirDate is { } date ? SeasonHelper.ToMonth(SeasonHelper.FromMonth(date.Month)) : 0,
                Score: work.Score);

        internal static bool IsAnimationProduction(string? staff)
            => staff?.Contains("动画制作", StringComparison.Ordinal) == true;

        /// <summary>这家公司负责动画制作的其他作品里，没有任何标记、不是今日一抽那部的，最多若干部。</summary>
        internal static IReadOnlyList<PersonWork> SelectStudioWorks(
            IEnumerable<PersonWork> works,
            int seedId,
            TodayThemeContext context)
            => works
                .Where(work => work.ID != seedId
                    && IsAnimationProduction(work.Staff)
                    && context.Statuses.GetValueOrDefault(work.ID) == AnimeTrackingStatus.None
                    && work.ID != context.ExcludedAnimeId)
                .DistinctBy(work => work.ID)
                .Take(LocalPoolSize)
                .ToList();

        private Task<IReadOnlyList<(
            int AnimeId,
            string TitleSnapshot,
            double PersonalRating,
            DateTimeOffset UpdatedAt)>> ReadArchiveThemeSeedsAsync(CancellationToken ct)
            => Task.Run(() => archive.GetRatedArchiveThemeSeedsAsync(ct), ct);

        /// <summary>逐部补作品详情（有缓存）；单部失败时用标题占位，不影响其他作品。</summary>
        private async Task<IReadOnlyDictionary<int, Anime>> ResolveAsync(
            IReadOnlyList<(int AnimeId, string? Title)> items,
            CancellationToken ct)
        {
            var result = new ConcurrentDictionary<int, Anime>();
            await Parallel.ForEachAsync(
                items,
                new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 4 },
                async (item, token) =>
                {
                    Anime? anime = null;
                    try
                    {
                        anime = await dataSource.GetAnimeDetailAsync(item.AnimeId, token);
                    }
                    catch (Exception ex) when (
                        ex is HttpRequestException
                        or MetadataServiceException
                        or InvalidOperationException
                        or System.Text.Json.JsonException
                        or TaskCanceledException)
                    {
                        if (ex is OperationCanceledException && token.IsCancellationRequested)
                            throw;

                        if (!token.IsCancellationRequested && ex is not MetadataServiceException { IsRateLimited: true })
                            _logger.LogWarning(ex, "今日主题作品 {AnimeId} 的详情加载失败，使用本地标题占位。", item.AnimeId);
                    }

                    result[item.AnimeId] = anime ?? new Anime(
                        item.AnimeId,
                        item.Title ?? AnimeTitleFallback.Untitled,
                        null,
                        [],
                        null,
                        null,
                        string.Empty,
                        0,
                        0);
                });
            return result;
        }

        private static string DescribeProgress(
            int animeId,
            TodayThemeContext context,
            IReadOnlyDictionary<int, AnimeProgressSnapshot> progress)
        {
            var status = context.Statuses.GetValueOrDefault(animeId);
            if (status == AnimeTrackingStatus.Completed)
            {
                return context.UpdatedAt.TryGetValue(animeId, out var finished)
                    ? $"看完于 {finished.ToLocalTime():M月d日}"
                    : "已看完";
            }

            return progress.TryGetValue(animeId, out var item) && item.CurrentEpisode > 0
                ? $"看到第 {item.CurrentEpisode} 集"
                : "";
        }

        private static string DescribeEvent(AnimeTrackingStatus status) => status switch
        {
            AnimeTrackingStatus.Watching => "开始追番",
            AnimeTrackingStatus.Completed => "看完",
            _ => "加进补番计划",
        };

        internal static (int Year, Season Season) SeasonOf(DateOnly date)
            => (date.Year, SeasonHelper.FromMonth(date.Month));

        internal static (int Year, Season Season) PreviousSeason((int Year, Season Season) current)
            => current.Season == Season.Winter
                ? (current.Year - 1, Season.Fall)
                : (current.Year, current.Season - 1);

        /// <summary>形态与年份，例如“TV · 2016”“剧场版 · 2002”。</summary>
        internal static string BuildMeta(Anime anime)
        {
            var year = anime.AirDate?.Year ?? (anime.SeasonYear > 0 ? anime.SeasonYear : (int?)null);
            return JoinParts(
                FormatText(anime.MediaFormat),
                year?.ToString(CultureInfo.InvariantCulture) ?? "");
        }

        private static string FormatText(AnimeMediaFormat format) => format switch
        {
            AnimeMediaFormat.Movie => "剧场版",
            AnimeMediaFormat.Ova => "OVA",
            AnimeMediaFormat.Ona => "网络",
            AnimeMediaFormat.Television => "TV",
            _ => "",
        };

        private static string JoinParts(params string[] parts)
            => string.Join(" · ", parts.Where(part => part.Length > 0));

        internal static string SeasonName(Season season) => season switch
        {
            Season.Winter => "冬季",
            Season.Spring => "春季",
            Season.Summer => "夏季",
            _ => "秋季",
        };

        /// <summary>解析标记时间；格式不一（可能来自导入），解析不了返回 null。</summary>
        internal static DateTimeOffset? ParseTimestamp(string value)
            => DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal,
                out var parsed)
                ? parsed
                : null;
    }
}
