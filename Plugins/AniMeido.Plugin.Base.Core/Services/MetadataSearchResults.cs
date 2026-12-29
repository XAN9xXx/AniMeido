using AniMeido.Contracts.Models;
using System.Globalization;

namespace AniMeido.Plugin.Base.Services;

internal sealed record SearchContext(string DataVersion, string SearchVersion, string AsOf);

internal sealed class MetadataSearchPage : MetadataResponse
{
    public string SearchVersion { get; set; } = "";
    public string AsOf { get; set; } = "";
    public int Total { get; set; }
    public bool Complete { get; set; }
    public List<MetadataSearchEntry> Items { get; set; } = [];
    public DateTimeOffset FetchedAt { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsOffline { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public SearchContext Context => new(DataVersion, SearchVersion, AsOf);

    internal bool Matches(SearchContext? expected) => expected is null || Context == expected;
}

internal sealed class MetadataSearchEntry
{
    public int Id { get; set; }
    public Dictionary<string, string> MainNames { get; set; } = [];
    public string MatchedName { get; set; } = "";
    public string? MatchedNameKind { get; set; }
    public int RelevanceOrder { get; set; }
    public string? FirstDate { get; set; }
    public string? Format { get; set; }
    public List<MetadataRating> Ratings { get; set; } = [];
}

internal sealed class MetadataCapabilities : MetadataResponse
{
    public MetadataVersionData? Data { get; set; }
}
internal sealed record MetadataVersionData(MetadataSearchCapability? Search);
internal sealed record MetadataSearchCapability(string SearchVersion, bool CompleteWorkSort);

internal static class MetadataCalendar
{
    internal static DateOnly Today(TimeProvider time) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(
        time.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai")).DateTime);
    internal static string Date(TimeProvider time) => Today(time).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

public sealed record ParticipantNameResult(int Id, string Name, string Alias, string? AvatarUrl)
{
    public bool HasAlias => !string.IsNullOrWhiteSpace(Alias);
}

internal sealed record ParticipantNamePage(List<ParticipantNameResult> Items, int NextOffset, int Total, SearchContext Context);

// 支持形态筛选、完整排序和跨页版本校验的检索能力。基础分页仍走 IAnimeDataSource。
internal interface IKeywordSearchSource
{
    Task<KeywordSearchPage> SearchPageAsync(KeywordSearchRequest request, CancellationToken ct);
}

internal sealed record KeywordSearchRequest(
    string Keyword,
    int Offset = 0,
    AnimeMediaFormat? Format = null,
    bool Complete = false,
    bool IncludeLowVotes = false,
    SearchContext? Expected = null,
    bool ForceRefresh = false);

internal readonly record struct KeywordSearchCursor(
    int Total, int NextOffset, SearchContext? Context = null, bool Complete = false, DateTimeOffset? OfflineAt = null);

internal sealed record KeywordSearchPage(IReadOnlyList<Anime> Items, KeywordSearchCursor Cursor)
{
    internal IEnumerable<(int Id, string Name)> MatchedNames { get; init; } = [];
}
