using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Exceptions;
using AniMeido.Plugin.Base.Services;
using System.Collections.ObjectModel;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace AniMeido.Plugin.Base.ViewModels
{
    public sealed record RelatedWorkRow(int Id, string Role, string Title)
    {
        public string Label => $"{Role}：{Title}";
    }
    public sealed record MusicListenLink(string Label, Uri Address);
    public sealed record MusicReleaseRow(string Title, string? ReleaseDate, string[] Tracks, MusicListenLink[] Links, string[] Credits)
    {
        public bool HasDetails => Credits.Length > 0 || Tracks.Length > 0;
        public bool HasCreditsAndTracks => Credits.Length > 0 && Tracks.Length > 0;
        public string DetailsLabel => Tracks.Length == 0 ? "专辑署名"
            : (Credits.Length > 0 ? "专辑署名 · " : "") + $"曲目（{Tracks.Length} 首）";
        public string DetailsName => $"{Title}，{DetailsLabel}";
        public bool HasDate => !string.IsNullOrWhiteSpace(ReleaseDate);

        internal static MusicReleaseRow From(MetadataMusicRelease release)
        {
            var tracks = (release.Tracks ?? []).Where(t => !string.IsNullOrWhiteSpace(t.Title)).ToArray();
            var multiDisc = tracks.Select(t => t.Disc ?? 1).Distinct().Count() > 1;
            var lines = tracks.Select(t => (multiDisc ? $"Disc {t.Disc ?? 1} · " : "")
                + (t.Position is {} n ? FormattableString.Invariant($"{n:0.##}. ") : "") + t.Title).ToArray();
            var links = new List<MusicListenLink>();
            foreach (var link in release.ListenLinks ?? [])
            {
                if (!Uri.TryCreate(link.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https"
                    || !uri.IsDefaultPort || uri.UserInfo.Length != 0) continue;
                var platform = (link.Platform, uri.IdnHost) switch
                {
                    ("apple-music", "music.apple.com") => "Apple Music",
                    ("spotify", "open.spotify.com") => "Spotify",
                    ("qq-music", "y.qq.com") => "QQ音乐",
                    ("netease", "music.163.com") => "网易云音乐",
                    ("youtube-music", "music.youtube.com") => "YouTube Music",
                    _ => null,
                };
                if (platform != null) links.Add(new($"在 {platform} 收听", uri));
            }
            var credits = (from credit in release.Credits ?? []
                           let names = string.Join("、", (credit.Names ?? []).Where(n => !string.IsNullOrWhiteSpace(n)))
                           where names.Length > 0 && !string.IsNullOrWhiteSpace(credit.Label)
                           select $"{credit.Label}：{names}").ToArray();
            return new(release.Title, release.ReleaseDate, lines, links.Distinct().ToArray(), credits);
        }
    }
    public sealed record MusicReleaseGroup(string Code, string Label, IReadOnlyList<MusicReleaseRow> Releases);

    public partial class AnimeDetailViewModel : ObservableObject
    {
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(DescriptionText))]
        private Anime? _animeDetail = null;
        [ObservableProperty]
        private bool _isLoading = false;
        [ObservableProperty]
        string? _errorMessage = null;
        [ObservableProperty]
        private bool _isError = false;
        [ObservableProperty]
        private bool _hasData = false;
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CurrentStatusHint))]
        [NotifyPropertyChangedFor(nameof(HasCurrentStatus))]
        private AnimeTrackingStatus _currentStatus = AnimeTrackingStatus.None;
        [ObservableProperty]
        private bool _isCurrentSeason = false;
        [ObservableProperty]
        private bool _isOldSeason = false;
        [ObservableProperty]
        private bool _isUpcoming = false;
        [ObservableProperty]
        private string _releasePhaseText = "日期未知";
        [ObservableProperty]
        private string _mediaFormatText = "其他动画";
        [ObservableProperty]
        private string? _studiosText = null;
        [ObservableProperty]
        private string _ratingText = "";
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasRatingData))]
        private IReadOnlyList<RatingSourceRow> _ratingRows = [];
        [ObservableProperty]
        private string _compositeRatingText = "";
        [ObservableProperty]
        private string _compositeSampleNotice = "";

        public bool HasRatingData => RatingRows.Count > 0;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasRelatedWorks))]
        private IReadOnlyList<RelatedWorkRow> _relatedWorks = [];
        public bool HasRelatedWorks => RelatedWorks.Count > 0;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasMusic))]
        private IReadOnlyList<MusicReleaseGroup> _musicGroups = [];
        public bool HasMusic => MusicGroups.Count > 0;

        public string DescriptionText => AnimeDetail switch
        {
            null => string.Empty,
            { } anime when PersonalAnimeDataSource.IsUnavailable(anime) => "资料不可用",
            { } anime => anime.Description,
        };

        public ObservableCollection<CharacterRole> Characters { get; private set; } = new();

        private int _lastAnimeID;
        private readonly IAnimeDataSource _animeDataSource;
        private readonly TrackingService _trackingService;
        private readonly MetadataDataSource _ratingSource;
        private readonly ILogger _logger;
        private int _loadVersion;

        public ObservableCollection<TrackingActionDescriptor> TrackingActions
        {
            get;
        } = new(TrackingActionDescriptor.CreateDefaults());

        public IReadOnlyList<TrackingActionDescriptor> VisibleTrackingActions =>
            TrackingActions.Where(action => action.IsVisible).ToArray();

        public bool HasCurrentStatus =>
            CurrentStatus != AnimeTrackingStatus.None;

        public string CurrentStatusHint
        {
            get
            {
                var action = TrackingActions.FirstOrDefault(candidate =>
                    candidate.Status == CurrentStatus);
                return action is null
                    ? string.Empty
                    : $"当前标记：{action.ActiveLabel}";
            }
        }

        public AnimeDetailViewModel(
            IAnimeDataSource dataSource,
            TrackingService trackingService,
            MetadataDataSource ratingSource,
            ILogger logger)
        {
            _animeDataSource = dataSource;
            _trackingService = trackingService;
            _ratingSource = ratingSource;
            _logger = logger;
        }



        [RelayCommand(AllowConcurrentExecutions = true)]
        private async Task LoadDetailAsync(int animeID, CancellationToken ct = default)
        {
            var loadVersion = Interlocked.Increment(ref _loadVersion);
            IsLoading = true;
            IsError = false;
            ErrorMessage = null;
            HasData = false;
            AnimeDetail = null;
            StudiosText = null;
            RatingText = "";
            RatingRows = [];
            RelatedWorks = [];
            MusicGroups = [];
            CompositeRatingText = "";
            CompositeSampleNotice = "";
            Characters.Clear();
            _lastAnimeID = animeID;
            try
            {
                var animeDetail = await _animeDataSource.GetAnimeDetailAsync(
                    animeID,
                    ct);
                if (!IsCurrentLoad(loadVersion, ct))
                {
                    return;
                }

                AnimeDetail = animeDetail;
                if (animeDetail is null)
                {
                    HasData = false;
                    IsError = true;
                    ErrorMessage = "未找到该番剧或数据暂不可用。";
                    return;
                }

                HasData = true;

                await Task.WhenAll(
                    LoadStudiosAsync(animeID, loadVersion, ct),
                    LoadCharactersAsync(animeID, loadVersion, ct),
                    LoadPresentationDetailsAsync(animeDetail, loadVersion, ct)
                );
                if (!IsCurrentLoad(loadVersion, ct))
                {
                    return;
                }

                var releasePhase = AnimeReleaseClassifier.Classify(
                    animeDetail,
                    DateOnly.FromDateTime(DateTime.Today));
                IsCurrentSeason = releasePhase
                    == AnimeReleasePhase.CurrentSeason;
                IsOldSeason = releasePhase == AnimeReleasePhase.Past;
                IsUpcoming = releasePhase == AnimeReleasePhase.Upcoming;
                ReleasePhaseText = AnimeReleaseClassifier.GetPhaseText(
                    releasePhase);
                MediaFormatText = AnimeReleaseClassifier.GetMediaFormatText(
                    animeDetail.MediaFormat);

                var status = await _trackingService.GetStatusAsync(animeID);
                if (!IsCurrentLoad(loadVersion, ct))
                {
                    return;
                }

                CurrentStatus = status ?? AnimeTrackingStatus.None;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
            catch (Exception ex) when (ex is HttpRequestException
                or MetadataServiceException or TaskCanceledException
                or InvalidOperationException or JsonException)
            {
                if (!IsCurrentLoad(loadVersion, ct))
                {
                    return;
                }

                if (ex is not MetadataServiceException { IsRateLimited: true })
                    _logger.LogError(ex, "Anime detail load failed for {AnimeId}.", animeID);
                ErrorMessage = ex switch
                {
                    HttpRequestException => $"网络请求失败：{ex.Message}",
                    MetadataServiceException { IsRateLimited: true } => MetadataServiceException.RateLimitMessage,
                    MetadataServiceException => $"数据源请求失败：{ex.Message}",
                    TaskCanceledException => "网络请求超时，请检查网络后重试",
                    _ => $"数据解析失败：{ex.Message}",
                };
                IsError = true;
            }
            finally
            {
                if (loadVersion == _loadVersion)
                    IsLoading = false;
            }
        }

        [RelayCommand]
        private void RetryLoad()
        {
            LoadDetailCommand.Execute(_lastAnimeID);
        }


        /// <summary>统一设置番剧状态：已设置则取消，未设置则设置。</summary>
        [RelayCommand]
        private async Task SetTrackingStatusAsync(AnimeTrackingStatus status)
        {
            if (_lastAnimeID <= 0) return;
            if (CurrentStatus == status)
            {
                await _trackingService.RemoveStatusAsync(_lastAnimeID);
                CurrentStatus = AnimeTrackingStatus.None;
            }
            else
            {
                await _trackingService.SetStatusAsync(_lastAnimeID, status);
                CurrentStatus = status;
            }
        }

        partial void OnCurrentStatusChanged(AnimeTrackingStatus value)
        {
            foreach (var action in TrackingActions)
            {
                action.IsSelected = action.Status == value;
            }
        }

        partial void OnIsCurrentSeasonChanged(bool value)
        {
            UpdateTrackingActionAvailability();
        }

        partial void OnIsOldSeasonChanged(bool value)
        {
            UpdateTrackingActionAvailability();
        }

        partial void OnIsUpcomingChanged(bool value)
        {
            UpdateTrackingActionAvailability();
        }

        private void UpdateTrackingActionAvailability()
        {
            // 未上映的作品同样可以“追番”：AnimeTrackingStatus.Watching 的语义
            // 覆盖“正在追”和“未上映，计划追”两种情况。
            foreach (var action in TrackingActions)
            {
                action.UpdateAvailability(
                    IsCurrentSeason || IsUpcoming,
                    IsOldSeason);
            }

            OnPropertyChanged(nameof(VisibleTrackingActions));
        }

        private async Task LoadStudiosAsync(
            int animeID,
            int loadVersion,
            CancellationToken cancellationToken)
        {
            try
            {
                var studios = await _animeDataSource.GetStudioAsync(
                    animeID,
                    cancellationToken);
                if (!IsCurrentLoad(loadVersion, cancellationToken))
                {
                    return;
                }

                StudiosText = studios.Count > 0
                    ? $"制作/原作：{string.Join("、", studios.Select(s => s.Name))}"
                    : null;
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or MetadataServiceException)
            {
                if (IsCurrentLoad(loadVersion, cancellationToken) && ex is not MetadataServiceException { IsRateLimited: true })
                    _logger.LogWarning(ex, "Studio information unavailable for {AnimeId}; keeping the main detail.", animeID);
            }
        }

        private async Task LoadCharactersAsync(
            int animeID,
            int loadVersion,
            CancellationToken cancellationToken)
        {
            try
            {
                var characters = await _animeDataSource.GetCharacterRolesAsync(
                    animeID,
                    cancellationToken);
                if (!IsCurrentLoad(loadVersion, cancellationToken))
                {
                    return;
                }

                Characters.Clear();
                foreach (var c in characters)
                    Characters.Add(c);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or MetadataServiceException)
            {
                if (IsCurrentLoad(loadVersion, cancellationToken) && ex is not MetadataServiceException { IsRateLimited: true })
                    _logger.LogWarning(ex, "Character information unavailable for {AnimeId}; keeping the main detail.", animeID);
            }
        }

        private async Task LoadPresentationDetailsAsync(Anime anime, int loadVersion, CancellationToken ct)
        {
            if (PersonalAnimeDataSource.IsUnavailable(anime)) return;
            var details = await _ratingSource.GetPresentationDetailsAsync(anime.ID, ct);
            if (!IsCurrentLoad(loadVersion, ct) || details is null) return;
            RelatedWorks = (from work in details.RelatedWorks
                            let role = work.Relation switch { "prequel" => "前作", "sequel" => "续作", "side-story" => "番外", _ => null }
                            where role != null && work.Id > 0 && work.Id != anime.ID && !string.IsNullOrWhiteSpace(work.Title)
                            select new RelatedWorkRow(work.Id, role, work.Title)).ToArray();
            MusicGroups = (from groupInfo in new[] { ("opening", "OP", "片头曲"), ("ending", "ED", "片尾曲"), ("soundtrack", "OST", "原声带") }
                           let releases = details.MusicReleases.Where(r => r.Relation == groupInfo.Item1 && !string.IsNullOrWhiteSpace(r.Title))
                               .Select(MusicReleaseRow.From).ToArray()
                           where releases.Length > 0
                           select new MusicReleaseGroup(groupInfo.Item2, groupInfo.Item3, releases)).ToArray();
            RatingRows = RatingPresentation.CreateRows(details.Ratings, details.AsOf);
            var result = CompositeRating.Calculate(details.Ratings, details.FirstDate, details.AsOf);
            CompositeRatingText = result is { } composite
                && composite.IsEligible(includeLowVotes: true)
                ? composite.Score.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) : "—";
            CompositeSampleNotice = result is { } sample
                && sample.IsEligible(includeLowVotes: true) && !sample.IsEligible() ? "评分人数较少" : "";
            RatingText = RatingPresentation.Format(details.Ratings, details.FirstDate, details.AsOf);
        }

        private bool IsCurrentLoad(
            int loadVersion,
            CancellationToken cancellationToken)
            => !cancellationToken.IsCancellationRequested
                && loadVersion == _loadVersion;
    }
}
