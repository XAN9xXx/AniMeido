using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Exceptions;
using Microsoft.Extensions.Logging;

namespace AniMeido.Plugin.Base.Services
{
    public class LocalSearchService
    {
        private static readonly AnimeTrackingStatus[] SearchOrder =
        [
            AnimeTrackingStatus.Watching,
            AnimeTrackingStatus.PlanToWatch,
            AnimeTrackingStatus.NotInterested,
            AnimeTrackingStatus.Following,
            AnimeTrackingStatus.Completed,
            AnimeTrackingStatus.Dropped,
        ];

        private readonly TrackingService _tracking;
        private readonly IAnimeDataSource _dataSource;
        private readonly ILogger<LocalSearchService> _logger;
        internal LocalSearchService(
            TrackingService tracking,
            IAnimeDataSource dataSource,
            ILogger<LocalSearchService> logger)
        {
            _tracking = tracking;
            _dataSource = dataSource;
            _logger = logger;
        }


        /// <summary>
        /// 搜索已标记的番剧（不含屏蔽）。匹配标题和别名，不区分大小写。
        /// </summary>
        public async Task<List<SearchResult>> SearchTrackedAsync(string query, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(query))
                return [];

            query = query.Trim();
            var groups = await _tracking.GetAnimeIdsGroupedByStatusAsync();
            var candidates = SearchOrder
                .SelectMany(status => groups.GetValueOrDefault(status) ?? [],
                    (status, id) => (Id: id, Status: status))
                .DistinctBy(item => item.Id)
                .ToArray();

            // 每个请求只写自己的位置。保留分组和组内的更新时间顺序，不依赖详情返回顺序。
            var matches = new SearchResult?[candidates.Length];
            await Parallel.ForAsync(0, candidates.Length,
                new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
                async (index, token) =>
                {
                    var (id, status) = candidates[index];
                    var anime = await TryGetAnimeAsync(id, token);
                    if (anime is not null && MatchesQuery(anime, query))
                        matches[index] = new SearchResult(anime, status);
                });

            return matches.OfType<SearchResult>().ToList();
        }

        private async Task<Anime?> TryGetAnimeAsync(int animeId, CancellationToken ct)
        {
            // 本地搜索不直接从 detail 缓存反序列化（缓存格式为 SubjectResponse），
            // 由 IAnimeDataSource.GetAnimeDetailAsync 内部处理缓存。
            try
            {
                return await _dataSource.GetAnimeDetailAsync(animeId, ct);
            }
            catch (OperationCanceledException)
                when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException
                or MetadataServiceException or TaskCanceledException)
            {
                if (!ct.IsCancellationRequested && ex is not MetadataServiceException { IsRateLimited: true })
                    _logger.LogWarning(ex, "Local search skipped unavailable anime {AnimeId}.", animeId);
                return null;
            }
        }


        /// <summary>
        /// 匹配标题、别名（原名、外文名）。不匹配简介：常见词在简介里出现得太多，
        /// 会把大半收藏都搜出来。
        /// </summary>
        internal static bool MatchesQuery(Anime anime, string query)
        {
            if (anime.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
                return true;

            if (anime.AlternateTitles?.Any(title => title.Contains(query, StringComparison.OrdinalIgnoreCase)) == true)
                return true;

            return false;
        }
    }


    public class SearchResult
    {
        public Anime Anime { get; }
        public AnimeTrackingStatus TrackingStatus { get; }

        public SearchResult(Anime anime, AnimeTrackingStatus status)
        {
            Anime = anime;
            TrackingStatus = status;
        }
    }
}
