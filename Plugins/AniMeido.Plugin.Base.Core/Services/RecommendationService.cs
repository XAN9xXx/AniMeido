using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using Microsoft.Data.Sqlite;
using System.Globalization;

namespace AniMeido.Plugin.Base.Services;

public sealed partial class RecommendationService : IAsyncDisposable
{
    private readonly SqliteConnectionFactory _dbFactory;
    private readonly TrackingService _tracking;
    private readonly SavedTagService _savedTags;
    private readonly ArchiveService _archive;
    private readonly BrowseHistoryService _history;
    private readonly ActionCenterService _actionCenter;
    private readonly RecommendationSnapshotStore _snapshots;
    private readonly RecommendationCandidateProvider _candidates;
    private readonly SemaphoreSlim _refreshGate = new(1);
    private readonly SemaphoreSlim _personalWriteGate = new(1);
    private RecommendationCandidateProvider.CandidateRound? _round;
    private DateTimeOffset _roundGeneratedAt;
    private RecommendationSnapshot? _committedSnapshot;
    internal TimeProvider Clock { get; set; } = TimeProvider.System;
    private readonly ServiceOperationLifetime _lifetime = new();

    public RecommendationService(
        SqliteConnectionFactory dbFactory,
        TrackingService tracking,
        SavedTagService savedTags,
        ArchiveService archive,
        BrowseHistoryService history,
        ActionCenterService actionCenter,
        CacheService cache,
        RecommendationCandidateProvider candidates)
    {
        _dbFactory = dbFactory;
        _tracking = tracking;
        _savedTags = savedTags;
        _archive = archive;
        _history = history;
        _actionCenter = actionCenter;
        _snapshots = new RecommendationSnapshotStore(cache);
        _candidates = candidates;
    }

    public async Task<IReadOnlyList<RecommendationFeature>> GetPreviewTagsAsync(
        int animeId, CancellationToken cancellationToken = default)
        => (await GetPreviewAsync(animeId, cancellationToken)).Tags;

    internal async Task<RecommendationPreview> GetPreviewAsync(int animeId, CancellationToken cancellationToken)
    {
        using var request = _lifetime.Begin(cancellationToken);
        return await _candidates.GetPreviewAsync(animeId, request.Token);
    }

    public async Task<AnimeTrackingStatus?> GetTrackingStatusAsync(int animeId)
    {
        using var request = _lifetime.Begin();
        return await _tracking.GetStatusAsync(animeId);
    }

    public async Task<(AnimeTrackingStatus? Status, bool Changed)> ToggleFollowingAsync(int animeId,
        CancellationToken cancellationToken = default)
    {
        using var request = _lifetime.Begin(cancellationToken);
        cancellationToken = request.Token;
        using var operation = _dbFactory.Access.BeginWrite();
        var result = await _tracking.ToggleFollowingAsync(animeId, cancellationToken);
        if (result.Changed) await _snapshots.InvalidateAsync();
        return result;
    }

    public PreferenceService Preferences => _archive.Preferences;

    public IReadOnlyList<RecommendationFeatureProfile> LastProfile
    {
        get;
        private set;
    } = [];

    internal static bool IsSnapshotFresh(RecommendationSnapshot snapshot, DateTimeOffset now)
        => RecommendationSnapshotStore.IsFresh(snapshot, now);

    public async Task<RecommendationSnapshot?> GetCachedSnapshotAsync(
        bool allowExpired,
        CancellationToken cancellationToken = default)
    {
        using var request = _lifetime.Begin(cancellationToken);
        return await Task.Run(async () =>
        {
            var snapshot = await _snapshots.ReadAsync(allowExpired, request.Token);
            if (snapshot is null) return null;
            return await FilterRatedItemsCoreAsync(snapshot, request.Token);
        }, request.Token)
            .ConfigureAwait(false);
    }

    public async Task<RecommendationSnapshot> FilterRatedItemsAsync(RecommendationSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        using var request = _lifetime.Begin(cancellationToken);
        return await Task.Run(() => FilterRatedItemsCoreAsync(snapshot, request.Token), request.Token)
            .ConfigureAwait(false);
    }

    private async Task<RecommendationSnapshot> FilterRatedItemsCoreAsync(RecommendationSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        await _refreshGate.WaitAsync(cancellationToken);
        try
        {
            snapshot = RestoreCommittedSnapshot(snapshot);
            var excluded = await ReadUnavailableIdsAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var filtered = snapshot with { Items = snapshot.Items.Where(item => !excluded.Contains(item.Anime.ID)).ToArray() };
            RememberFilteredSnapshot(filtered);
            if (_roundGeneratedAt == snapshot.GeneratedAt) _round?.Exclude(excluded);
            return filtered;
        }
        finally { _refreshGate.Release(); }
    }

    private void RememberFilteredSnapshot(RecommendationSnapshot snapshot)
    {
        if (_committedSnapshot is null || (_committedSnapshot.GeneratedAt == snapshot.GeneratedAt
            && _committedSnapshot.SchemaVersion == snapshot.SchemaVersion))
            Volatile.Write(ref _committedSnapshot, snapshot);
    }

    private RecommendationSnapshot RestoreCommittedSnapshot(RecommendationSnapshot snapshot)
        => Volatile.Read(ref _committedSnapshot) is { } committed && committed.GeneratedAt == snapshot.GeneratedAt
            && committed.SchemaVersion == snapshot.SchemaVersion ? committed : snapshot;

    public async Task<RecommendationGeneration?> RefreshAsync(
        CancellationToken cancellationToken = default,
        bool preferNewBatch = false,
        IReadOnlySet<int>? displayedIds = null)
    {
        using var request = _lifetime.Begin(cancellationToken);
        return await Task.Run(() => RefreshCoreAsync(request.Token, preferNewBatch, displayedIds), request.Token)
            .ConfigureAwait(false);
    }

    private async Task<RecommendationGeneration?> RefreshCoreAsync(
        CancellationToken cancellationToken,
        bool preferNewBatch,
        IReadOnlySet<int>? displayedIds)
    {
        await _refreshGate.WaitAsync(cancellationToken);
        try
        {
            var generatedAt = Clock.GetUtcNow();
            var roundDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(generatedAt, Clock.LocalTimeZone).DateTime);
            var snapshotRevision = _snapshots.Revision;
            var cacheGeneration = _snapshots.CaptureCacheGeneration();
            var previousSnapshot = preferNewBatch
                ? await _snapshots.ReadAsync(
                    allowExpired: true,
                    cancellationToken)
                : null;
            var previousIds = preferNewBatch
                ? displayedIds is { Count: > 0 }
                    ? displayedIds.ToHashSet()
                    : previousSnapshot?.Items
                        .Select(item => item.Anime.ID)
                        .ToHashSet()
                : null;
            var tracking = await _tracking.GetAllTrackingAsync();
            var hidden = await ReadHiddenAnimeAsync(cancellationToken);
            var rated = await _archive.GetRatedArchiveSeedsAsync(cancellationToken);
            var choices = await Preferences.ReadAsync(cancellationToken);
            var excluded = tracking.Select(item => item.AnimeId)
                .Concat(hidden.Select(item => item.AnimeId))
                .Concat(rated.Select(item => item.AnimeId))
                .Concat(choices.Works.Where(pair => pair.Value.Attitude.HasValue).Select(pair => pair.Key))
                .ToHashSet();
            var preferences = await ReadFeaturePreferencesAsync(
                cancellationToken);
            preferences = preferences.Where(p => !p.Invalid).ToList();
            var savedTags = (await _savedTags.GetSavedTagStatesAsync()).Where(t => !t.Invalid).Select(t => t.Name).ToList();
            var (profile, taste) = await BuildProfileAsync(tracking, rated, choices, preferences,
                savedTags, generatedAt, cancellationToken);
            var ranking = taste.Ranking;
            var completion = taste.Completion;
            var overview = new RecommendationOverview(completion.Total, completion.Liked,
                completion.Labeled - completion.Liked - completion.Disliked, completion.Disliked,
                taste.Labels, taste.UsableLabels, ranking.HasCombinations);
            // 用户刚纠正了口味时，允许按新依据重排同一部作品，不能在没找到新作时恢复旧理由。
            if (previousSnapshot is not null && (!SameProfile(previousSnapshot.RoundProfile, profile)
                || previousSnapshot.Overview != overview
                || (previousSnapshot.IsPersonalized && !TasteBasis.SameSignals(previousSnapshot.RoundTaste, ranking.SnapshotBasis))))
                previousSnapshot = null;
            else if (previousIds is not null)
                excluded.UnionWith(previousIds);
            excluded = _candidates.ExpandKnownExcludedIds(excluded);

            IReadOnlyList<RecommendationItem> items;
            RecommendationCandidateProvider.CandidateRound? newRound = null;
            var personalized = profile.Any(item => item.IsActiveForRecommendation ||
                (ranking.HasCombinations && item.HasPositiveExample));
            if (personalized)
            {
                // 同一天、同一口味下，换一批和下拉共用游标。只排除上一屏会让第三批又回到第一批。
                if (previousSnapshot is { IsPersonalized: true, HasMore: true }
                    && _round is { HasMore: true } active && _roundGeneratedAt == previousSnapshot.GeneratedAt
                    && active.Today == roundDate)
                {
                    active.Exclude(excluded);
                    newRound = active;
                }
                else
                {
                    newRound = _candidates.CreateRound(profile, excluded, roundDate, ranking);
                }
                var completed = tracking.Where(t => t.Status == AnimeTrackingStatus.Completed).Select(t => t.AnimeId);
                items = await GenerateBatchAsync(newRound, profile, completed, previousSnapshot,
                    cancellationToken);
                if (items.Count == 0 && !newRound.HasMore)
                {
                    items = await _candidates.GetPopularAsync(
                        newRound.ExcludedIds,
                        cancellationToken, profile);
                    personalized = false;
                    newRound = null;
                }
            }
            else
            {
                items = await _candidates.GetPopularAsync(
                    excluded,
                    cancellationToken, profile);
            }

            // 详情页、另一端同步等也能修改学习开关，不能只看推荐页自身的写入版本。
            var currentChoices = await Preferences.ReadAsync(cancellationToken);
            if (choices.Habits != currentChoices.Habits || choices.Works.Count != currentChoices.Works.Count ||
                choices.Works.Any(p => !currentChoices.Works.TryGetValue(p.Key, out var value) || p.Value != value))
                return null;
            var suppressed = new HashSet<int>();
            var currentUnavailable = await ReadUnavailableIdsAsync(cancellationToken, suppressed);
            if (!suppressed.SetEquals(tracking.Where(t => t.Status is AnimeTrackingStatus.Blocked
                or AnimeTrackingStatus.NotInterested).Select(t => t.AnimeId)))
                return null;
            excluded = _candidates.ExpandKnownExcludedIds(excluded);
            items = items.Where(item => !excluded.Contains(item.Anime.ID) && !currentUnavailable.Contains(item.Anime.ID))
                .DistinctBy(item => item.Anime.ID)
                .Take(20)
                .ToArray();
            if (preferNewBatch
                && items.Count == 0
                && previousSnapshot is not null
                && newRound?.HasMore != true)
            {
                if (snapshotRevision != _snapshots.Revision)
                    return null;
                LastProfile = profile;
                var unavailable = currentUnavailable;
                return new RecommendationGeneration(
                    previousSnapshot with { Items = previousSnapshot.Items.Where(item => !unavailable.Contains(item.Anime.ID)).ToArray() },
                    profile);
            }

            var snapshot = new RecommendationSnapshot(
                RecommendationSnapshot.CurrentSchemaVersion,
                generatedAt,
                personalized,
                items,
                profile.Count == 0 ? null : profile,
                newRound?.HasMoreAfterConsuming(items.Select(item => item.Anime.ID)) == true)
            {
                Overview = personalized ? overview : overview with { UsesCombinations = false },
                RoundTaste = newRound?.Taste?.SnapshotBasis,
            };
            if (!await _snapshots.TryWriteAsync(snapshot, cacheGeneration,
                snapshotRevision, cancellationToken))
                return null;
            LastProfile = profile;
            newRound?.Consume(items.Select(item => item.Anime.ID));
            _round = newRound;
            _roundGeneratedAt = snapshot.GeneratedAt;
            Volatile.Write(ref _committedSnapshot, snapshot);
            return new RecommendationGeneration(snapshot, profile);
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    public async Task<RecommendationPageBatch> LoadMoreAsync(
        RecommendationSnapshot snapshot,
        IReadOnlySet<int> removedIds,
        CancellationToken cancellationToken = default)
    {
        using var request = _lifetime.Begin(cancellationToken);
        return await Task.Run(() => LoadMoreCoreAsync(snapshot, removedIds, request.Token), request.Token)
            .ConfigureAwait(false);
    }

    private async Task<RecommendationPageBatch> LoadMoreCoreAsync(
        RecommendationSnapshot snapshot,
        IReadOnlySet<int> removedIds,
        CancellationToken cancellationToken)
    {
        await _refreshGate.WaitAsync(cancellationToken);
        try
        {
            var suppliedIds = snapshot.Items.Select(item => item.Anime.ID).ToHashSet();
            snapshot = RestoreCommittedSnapshot(snapshot);
            var snapshotRevision = _snapshots.Revision;
            var cacheGeneration = _snapshots.CaptureCacheGeneration();
            var completed = new HashSet<int>();
            var unavailable = await ReadUnavailableIdsAsync(cancellationToken, completed: completed);
            unavailable.UnionWith(_candidates.ExpandKnownExcludedIds(removedIds));
            var shownIds = snapshot.Items.Select(item => item.Anime.ID).ToArray();
            snapshot = snapshot with { Items = snapshot.Items.Where(item => !unavailable.Contains(item.Anime.ID)).ToArray() };
            if (snapshot.SchemaVersion != RecommendationSnapshot.CurrentSchemaVersion)
                return new RecommendationPageBatch(snapshot with { HasMore = false }, []);
            if (!snapshot.IsPersonalized || !snapshot.HasMore)
            {
                RememberFilteredSnapshot(snapshot);
                return new RecommendationPageBatch(snapshot, snapshot.Items.Where(item => !suppliedIds.Contains(item.Anime.ID)).ToArray());
            }

            var profile = snapshot.RoundProfile ?? [];
            if (profile.Count == 0)
                return new RecommendationPageBatch(snapshot with { HasMore = false }, []);
            var excluded = unavailable.Concat(shownIds)
                .ToHashSet();
            if (_round is null || _roundGeneratedAt != snapshot.GeneratedAt)
            {
                _round = _candidates.CreateRound(profile, excluded,
                    DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(snapshot.GeneratedAt, Clock.LocalTimeZone).DateTime),
                    new TasteRanking(snapshot.RoundTaste ?? new([], 0)));
                _roundGeneratedAt = snapshot.GeneratedAt;
            }
            _round.Exclude(excluded);
            var items = await GenerateBatchAsync(_round, profile, completed, snapshot, cancellationToken);
            var currentUnavailable = await ReadUnavailableIdsAsync(cancellationToken);
            _round.Exclude(currentUnavailable);
            items = items.Where(item => !currentUnavailable.Contains(item.Anime.ID)).ToArray();
            snapshot = snapshot with { Items = snapshot.Items.Where(item => !currentUnavailable.Contains(item.Anime.ID)).ToArray() };
            var updated = snapshot with
            {
                Items = snapshot.Items.Concat(items)
                    .DistinctBy(item => item.Anime.ID).ToArray(),
                HasMore = _round.HasMoreAfterConsuming(items.Select(item => item.Anime.ID)),
            };
            // An invalidated cache must stay removed, but this page can keep
            // browsing its existing round (including edits to next-round preferences).
            if (snapshotRevision == _snapshots.Revision
                && await _snapshots.MatchesRoundAsync(snapshot.GeneratedAt, cancellationToken))
            {
                if (await _snapshots.TryWriteAsync(updated, cacheGeneration, snapshotRevision, cancellationToken))
                    return CommitBatch(_round, updated, suppliedIds);
            }
            if (snapshotRevision != _snapshots.Revision)
            {
                var currentExcluded = await ReadUnavailableIdsAsync(cancellationToken);
                currentExcluded.UnionWith(unavailable);
                _round.Exclude(currentExcluded);
                items = items.Where(item => !currentExcluded.Contains(item.Anime.ID))
                    .ToArray();
                updated = updated with
                {
                    Items = snapshot.Items.Concat(items)
                        .Where(item => !currentExcluded.Contains(item.Anime.ID))
                        .DistinctBy(item => item.Anime.ID).ToArray(),
                    HasMore = _round.HasMoreAfterConsuming(items.Select(item => item.Anime.ID)),
                };
            }
            cancellationToken.ThrowIfCancellationRequested();
            return CommitBatch(_round, updated, suppliedIds);
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private RecommendationPageBatch CommitBatch(RecommendationCandidateProvider.CandidateRound round,
        RecommendationSnapshot snapshot, IReadOnlySet<int> suppliedIds)
    {
        // 缓存一旦完成写入，同步提交消费和恢复状态；离页由 ViewModel 决定是否展示。
        round.Consume(snapshot.Items.Select(item => item.Anime.ID));
        Volatile.Write(ref _committedSnapshot, snapshot);
        return new(snapshot, snapshot.Items.Where(item => !suppliedIds.Contains(item.Anime.ID)).ToArray());
    }

    private async Task<IReadOnlyList<RecommendationItem>> GenerateBatchAsync(
        RecommendationCandidateProvider.CandidateRound round,
        IReadOnlyList<RecommendationFeatureProfile> profile,
        IEnumerable<int> completed,
        RecommendationSnapshot? previous,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var window = await _candidates.GetNextWindowAsync(round, 30, cancellationToken);
            if (window.Count == 0)
            {
                if (!round.HasMore) return [];
                continue;
            }
            var known = window.Any(item => item.PrequelIds.Length > 0)
                ? completed.Select(_candidates.KnownId).ToHashSet() : null;
            // 上一屏刚推荐过前作时，近分优先让其他系列露面；它不代表用户已经看过。
            var lastPage = known is null ? null : previous?.Items
                .TakeLast(RecommendationScorer.RecentTarget + RecommendationScorer.ClassicTarget)
                .Select(item => _candidates.KnownId(item.Anime.ID)).ToHashSet();
            var ranked = RecommendationScorer.Rank(profile, window, round.Today, taste: round.Taste,
                completed: known, previous: lastPage);
            if (ranked.Count > 0) return ranked;
            // None of these candidates matched a positive feature. Do not keep
            // offering the same window or misreport it as source exhaustion.
            round.Consume(window.Select(item => item.Anime.ID));
        }
        // A bounded fetch may find only duplicates or excluded works. The
        // source cursors remain live; this is not genuine exhaustion.
        return [];
    }

    public async Task<IReadOnlyList<RecommendationFeaturePreference>> GetFeaturePreferencesAsync(
        CancellationToken cancellationToken = default)
    {
        using var request = _lifetime.Begin(cancellationToken);
        return await Task.Run(() => ReadFeaturePreferencesAsync(request.Token), request.Token)
            .ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<RecommendationFeaturePreference>> ReadFeaturePreferencesAsync(
        CancellationToken cancellationToken)
    {
        await using var connection = await _dbFactory.OpenAsync(
            cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT FeatureKind, FeatureKey, DisplayName, Adjustment, UpdatedAt, Invalid
            FROM recommendation_feature_preferences
            ORDER BY FeatureKind, DisplayName COLLATE NOCASE
            """;
        var result = new List<RecommendationFeaturePreference>();
        await using var reader = await command.ExecuteReaderAsync(
            cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new RecommendationFeaturePreference(
                (RecommendationFeatureKind)reader.GetInt32(0),
                reader.GetString(1),
                reader.GetString(2),
                (RecommendationAdjustment)reader.GetInt32(3),
                DateTimeOffset.Parse(
                    reader.GetString(4),
                    CultureInfo.InvariantCulture), reader.GetBoolean(5)));
        }

        return result;
    }

    public async Task SetFeaturePreferenceAsync(
        RecommendationFeature feature,
        RecommendationAdjustment? adjustment,
        CancellationToken cancellationToken = default)
    {
        using var request = _lifetime.Begin(cancellationToken);
        cancellationToken = request.Token;
        using var operation = _dbFactory.Access.BeginWrite();
        ValidateFeature(feature);
        await WritePersonalDataAsync(async () =>
        {
            await using var connection = await _dbFactory.OpenAsync(
                cancellationToken);
            await using var command = connection.CreateCommand();
            if (adjustment is null)
            {
                command.CommandText = """
                    DELETE FROM recommendation_feature_preferences
                    WHERE FeatureKind = @kind AND FeatureKey = @key
                    """;
            }
            else
            {
                command.CommandText = """
                    INSERT INTO recommendation_feature_preferences(
                        FeatureKind, FeatureKey, DisplayName,
                        Adjustment, UpdatedAt)
                    VALUES(@kind, @key, @name, @adjustment, @updatedAt)
                    ON CONFLICT(FeatureKind, FeatureKey) DO UPDATE SET
                        DisplayName = excluded.DisplayName,
                        Adjustment = excluded.Adjustment,
                        UpdatedAt = excluded.UpdatedAt
                    """;
                command.Parameters.AddWithValue("@name", feature.DisplayName.Trim());
                command.Parameters.AddWithValue("@adjustment", (int)adjustment.Value);
                command.Parameters.AddWithValue(
                    "@updatedAt",
                    DateTimeOffset.UtcNow.ToString("O"));
            }

            command.Parameters.AddWithValue("@kind", (int)feature.Kind);
            command.Parameters.AddWithValue("@key", feature.Key.Trim());
            await command.ExecuteNonQueryAsync(cancellationToken);
            await _snapshots.InvalidateAsync();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task ClearFeaturePreferencesAsync(
        CancellationToken cancellationToken = default)
    {
        using var request = _lifetime.Begin(cancellationToken);
        cancellationToken = request.Token;
        using var operation = _dbFactory.Access.BeginWrite();
        await WritePersonalDataAsync(async () =>
        {
            await using var connection = await _dbFactory.OpenAsync(
                cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM recommendation_feature_preferences";
            await command.ExecuteNonQueryAsync(cancellationToken);
            await _snapshots.InvalidateAsync();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<RecommendationHiddenAnime>> GetHiddenAnimeAsync(
        CancellationToken cancellationToken = default)
    {
        using var request = _lifetime.Begin(cancellationToken);
        return await Task.Run(() => ReadHiddenAnimeAsync(request.Token), request.Token)
            .ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<RecommendationHiddenAnime>> ReadHiddenAnimeAsync(
        CancellationToken cancellationToken)
    {
        await using var connection = await _dbFactory.OpenAsync(
            cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT AnimeId, TitleSnapshot, HiddenAt
            FROM recommendation_hidden_anime
            ORDER BY HiddenAt DESC
            """;
        var result = new List<RecommendationHiddenAnime>();
        await using var reader = await command.ExecuteReaderAsync(
            cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new RecommendationHiddenAnime(
                reader.GetInt32(0),
                reader.GetString(1),
                DateTimeOffset.Parse(
                    reader.GetString(2),
                    CultureInfo.InvariantCulture)));
        }

        return result;
    }

    public async Task HideAnimeAsync(
        int animeId,
        string title,
        CancellationToken cancellationToken = default)
    {
        using var request = _lifetime.Begin(cancellationToken);
        cancellationToken = request.Token;
        using var operation = _dbFactory.Access.BeginWrite();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(animeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        await WritePersonalDataAsync(async () =>
        {
            await using var connection = await _dbFactory.OpenAsync(
                cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO recommendation_hidden_anime(
                    AnimeId, TitleSnapshot, HiddenAt)
                VALUES(@animeId, @title, @hiddenAt)
                ON CONFLICT(AnimeId) DO UPDATE SET
                    TitleSnapshot = excluded.TitleSnapshot,
                    HiddenAt = excluded.HiddenAt
                """;
            command.Parameters.AddWithValue("@animeId", animeId);
            command.Parameters.AddWithValue("@title", title.Trim());
            command.Parameters.AddWithValue(
                "@hiddenAt",
                DateTimeOffset.UtcNow.ToString("O"));
            await command.ExecuteNonQueryAsync(cancellationToken);
            await _snapshots.InvalidateAsync();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task RestoreAnimeAsync(
        int animeId,
        CancellationToken cancellationToken = default)
    {
        using var request = _lifetime.Begin(cancellationToken);
        cancellationToken = request.Token;
        using var operation = _dbFactory.Access.BeginWrite();
        await WritePersonalDataAsync(async () =>
        {
            await using var connection = await _dbFactory.OpenAsync(
                cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM recommendation_hidden_anime WHERE AnimeId = @animeId
                """;
            command.Parameters.AddWithValue("@animeId", animeId);
            await command.ExecuteNonQueryAsync(cancellationToken);
            await _snapshots.InvalidateAsync();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task ClearHiddenAnimeAsync(
        CancellationToken cancellationToken = default)
    {
        using var request = _lifetime.Begin(cancellationToken);
        cancellationToken = request.Token;
        using var operation = _dbFactory.Access.BeginWrite();
        await WritePersonalDataAsync(async () =>
        {
            await using var connection = await _dbFactory.OpenAsync(
                cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM recommendation_hidden_anime";
            await command.ExecuteNonQueryAsync(cancellationToken);
            await _snapshots.InvalidateAsync();
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task WritePersonalDataAsync(Func<Task> write, CancellationToken cancellationToken)
    {
        await _personalWriteGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(write, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _personalWriteGate.Release();
        }
    }

    public async Task MarkNotInterestedAsync(
        int animeId,
        CancellationToken cancellationToken = default)
    {
        using var request = _lifetime.Begin(cancellationToken);
        cancellationToken = request.Token;
        using var operation = _dbFactory.Access.BeginWrite();
        cancellationToken.ThrowIfCancellationRequested();
        await _tracking.SetStatusAsync(
            animeId,
            AnimeTrackingStatus.NotInterested);
        await _snapshots.InvalidateAsync();
    }

    private static bool SameProfile(IReadOnlyList<RecommendationFeatureProfile>? previous,
        IReadOnlyList<RecommendationFeatureProfile> current)
    {
        if (previous is null) return current.Count == 0;
        if (previous.Count != current.Count) return false;
        for (int i = 0; i < previous.Count; i++)
        {
            var a = previous[i];
            var b = current[i];
            if (a.Feature != b.Feature || a.InferredScore != b.InferredScore || a.RatingSupport != b.RatingSupport ||
                a.Adjustment != b.Adjustment || a.IsSavedTag != b.IsSavedTag ||
                !a.Evidence.SequenceEqual(b.Evidence))
                return false;
        }
        return true;
    }

    private async Task<HashSet<int>> ReadUnavailableIdsAsync(CancellationToken cancellationToken,
        HashSet<int>? suppressed = null, HashSet<int>? completed = null)
    {
        await using var connection = await _dbFactory.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT AnimeId, NULL FROM anime_archives WHERE PersonalRating IS NOT NULL
            UNION ALL
            SELECT AnimeId, NULL FROM work_preferences WHERE Attitude IS NOT NULL
            UNION ALL
            SELECT AnimeId, Status FROM tracking
            UNION ALL
            SELECT AnimeId, NULL FROM recommendation_hidden_anime
            """;
        var result = new HashSet<int>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var id = reader.GetInt32(0);
            result.Add(id);
            if ((suppressed is null && completed is null) || reader.IsDBNull(1)) continue;
            var status = (AnimeTrackingStatus)reader.GetInt32(1);
            if (status is AnimeTrackingStatus.Blocked or AnimeTrackingStatus.NotInterested) suppressed?.Add(id);
            if (status == AnimeTrackingStatus.Completed) completed?.Add(id);
        }
        return _candidates.ExpandKnownExcludedIds(result);
    }

    private async Task<HashSet<int>> GetCompletedAnimeIdsAsync(
        CancellationToken cancellationToken)
    {
        await using var connection = await _dbFactory.OpenAsync(
            cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT DISTINCT AnimeId FROM episode_progress WHERE IsCompleted = 1
            """;
        var result = new HashSet<int>();
        await using var reader = await command.ExecuteReaderAsync(
            cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(reader.GetInt32(0));
        }

        return result;
    }


    private static void ValidateFeature(RecommendationFeature feature)
    {
        if (!Enum.IsDefined(feature.Kind))
        {
            throw new ArgumentOutOfRangeException(nameof(feature));
        }

        if (string.IsNullOrWhiteSpace(feature.Key)
            || feature.Key.Length > 100
            || string.IsNullOrWhiteSpace(feature.DisplayName)
            || feature.DisplayName.Length > 100)
        {
            throw new ArgumentException("推荐特征无效。", nameof(feature));
        }
    }

    public ValueTask DisposeAsync() => _lifetime.StopAsync(() =>
    {
        _refreshGate.Dispose();
        _personalWriteGate.Dispose();
        _snapshots.Dispose();
    });

}
