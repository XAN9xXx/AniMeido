using AniMeido.Contracts;
using AniMeido.Contracts.PersonalAnime;
using AniMeido.Plugin.Base.Models;

namespace AniMeido.Plugin.Base.Services;

internal sealed class PersonalAnimeContextReader(
    IAnimeDataSource source,
    TrackingService tracking,
    ActionCenterService actionCenter,
    ArchiveService archive,
    SavedTagService savedTags,
    BrowseHistoryService browseHistory,
    RecommendationService recommendations)
{
    private const int MaximumContextItems = 50;

    internal async Task<PersonalAnimeContextSnapshot> ReadAsync(PersonalAnimeContextRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Purpose);
        var categories = request.Categories;
        var includeSavedTags = categories.HasFlag(PersonalAnimeDataCategory.SavedBangumiTags);
        var includeProfile = categories.HasFlag(PersonalAnimeDataCategory.RecommendationProfile);
        var ids = request.AnimeIds.Where(id => id > 0).Distinct().Take(MaximumContextItems + 1).ToArray();
        if (ids.Length > MaximumContextItems || ids.Length == 0 && !includeProfile && !includeSavedTags)
        {
            throw new ArgumentException(
                $"授权快照必须包含 1–{MaximumContextItems} 部番剧，偏好画像任务可不选择番剧。",
                nameof(request));
        }

        ct.ThrowIfCancellationRequested();
        var items = ids.Length == 0 ? [] : await ReadItemsAsync(ids, categories, ct);
        var tags = includeSavedTags
            ? (await savedTags.GetSavedTagStatesAsync()).Where(t => !t.Invalid).Select(t => t.Name).ToList()
            : [];
        IReadOnlyList<PersonalAnimePreferenceFeature> profile = [];
        if (includeProfile)
        {
            var manual = await recommendations.GetFeaturePreferencesAsync(ct);
            profile = ProjectPreferences(recommendations.LastProfile, manual);
        }

        return new(Guid.NewGuid().ToString("N"), request.Purpose.Trim(), categories,
            DateTimeOffset.UtcNow, items, tags, profile);
    }

    private async Task<IReadOnlyList<PersonalAnimeContextItem>> ReadItemsAsync(
        int[] ids, PersonalAnimeDataCategory categories, CancellationToken ct)
    {
        var includePublic = categories.HasFlag(PersonalAnimeDataCategory.PublicMetadata);
        var includePlans = categories.HasFlag(PersonalAnimeDataCategory.PlansAndProgress);
        var includeRating = categories.HasFlag(PersonalAnimeDataCategory.PersonalRating);
        var includeArchive = categories.HasFlag(PersonalAnimeDataCategory.ArchiveTextAndHistory);
        var includeBrowse = categories.HasFlag(PersonalAnimeDataCategory.BrowseSummary);
        var statuses = categories.HasFlag(PersonalAnimeDataCategory.Tracking)
            ? (await tracking.GetAllTrackingAsync()).ToDictionary(item => item.AnimeId, item => item.Status)
            : null;
        // 计划和浏览记录也提供标题兜底；它们的其余内容只在请求相应类别时返回。
        var plans = (await actionCenter.GetPlansAsync(includeArchived: true, ct)).ToDictionary(item => item.AnimeId);
        var progress = includePlans ? await actionCenter.GetProgressAsync(ct) : null;
        var browse = (await browseHistory.GetHistoryAsync(PersonalAnimeSelectionReader.MaximumSelectionLimit, ct))
            .ToDictionary(item => item.AnimeId);

        var items = new List<PersonalAnimeContextItem>(ids.Length);
        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            var detail = includePublic ? await source.GetAnimeDetailAsync(id, ct) : null;
            var personal = includeRating || includeArchive ? await archive.GetArchiveAsync(id, ct) : null;
            var plan = plans.GetValueOrDefault(id);
            var played = progress?.GetValueOrDefault(id);
            var hasVisit = browse.TryGetValue(id, out var visit);

            items.Add(new PersonalAnimeContextItem(
                AnimeId: id,
                Title: detail?.Title ?? personal?.TitleSnapshot ?? plan?.TitleSnapshot ?? visit.Title ?? AnimeTitleFallback.Untitled,
                Description: Truncate(detail?.Description, 8_000),
                AirDate: detail?.AirDate,
                BangumiScore: detail?.Score,
                BangumiTags: includePublic ? (await source.GetTagsAsync(id, ct)).Take(30).Select(t => t.Name).ToArray() : [],
                Studios: includePublic ? (await source.GetStudioAsync(id, ct)).Take(10).Select(s => s.Name).ToArray() : [],
                VoiceActors: includePublic ? (await source.GetCVsAsync(id, ct)).Take(20).Select(v => v.Name).ToArray() : [],
                TrackingStatus: statuses is not null && statuses.TryGetValue(id, out var status) ? status : null,
                Plan: includePlans && plan is not null
                    ? new((int)plan.Priority, plan.TargetStartDate, plan.SortOrder, plan.UpdatedAt) : null,
                Progress: played is null ? null
                    : new(played.CurrentEpisode, played.PositionSeconds, played.DurationSeconds, played.LastWatchedAt),
                PersonalRating: includeRating ? personal?.PersonalRating : null,
                ArchiveSummary: includeArchive ? Truncate(personal?.SummaryNote, 8_000) : null,
                ArchiveEntries: includeArchive ? await ReadEntriesAsync(id, ct) : [],
                WatchHistory: includeArchive ? await ReadHistoryAsync(id, ct) : [],
                BrowseSummary: includeBrowse && hasVisit ? new(visit.ViewCount, new DateTimeOffset(visit.LastViewed)) : null));
        }
        return items;
    }

    private async Task<PersonalAnimeArchiveEntry[]> ReadEntriesAsync(int id, CancellationToken ct) =>
        (await archive.GetEntriesAsync(id, ct)).Take(10)
            .Select(item => new PersonalAnimeArchiveEntry(item.EntryId, item.OccurredAt, item.EpisodeNumber,
                Truncate(item.Body, 4_000) ?? string.Empty))
            .ToArray();

    private async Task<PersonalAnimeWatchEvent[]> ReadHistoryAsync(int id, CancellationToken ct) =>
        (await archive.GetWatchHistoryAsync(id, ct)).Take(50)
            .Select(item => new PersonalAnimeWatchEvent(item.EventId, item.OccurredAt, item.EpisodeFrom,
                item.EpisodeTo, item.EstimatedMinutes, item.Note, item.IsManual))
            .ToArray();

    internal static IReadOnlyList<PersonalAnimePreferenceFeature> ProjectPreferences(
        IReadOnlyList<RecommendationFeatureProfile> profile, IReadOnlyList<RecommendationFeaturePreference> manual)
    {
        var inferred = profile.Select(item => new PersonalAnimePreferenceFeature(
            item.Feature.KindText, item.Feature.Key, item.Feature.DisplayName, item.InferredScore,
            (int?)item.Adjustment, item.IsSavedTag, item.Evidence.Select(e => e.Title).ToArray()));
        var manualOnly = manual
            .Where(item => !item.Invalid && !profile.Any(p => p.Feature.Kind == item.Kind
                && string.Equals(p.Feature.Key, item.Key, StringComparison.OrdinalIgnoreCase)))
            .Select(item => new PersonalAnimePreferenceFeature(item.Kind.ToString(), item.Key, item.DisplayName,
                0, (int)item.Adjustment, false, []));
        return inferred.Concat(manualOnly)
            .OrderByDescending(item => Math.Abs(item.InferredScore + (item.ManualAdjustment ?? 0) * 6))
            .Take(50)
            .ToArray();
    }

    private static string? Truncate(string? value, int maximumLength)
        => string.IsNullOrEmpty(value) || value.Length <= maximumLength
            ? value
            : value[..maximumLength];
}
