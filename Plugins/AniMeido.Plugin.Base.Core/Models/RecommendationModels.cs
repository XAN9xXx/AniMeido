using AniMeido.Contracts.Models;
using System.Globalization;

namespace AniMeido.Plugin.Base.Models;

public enum RecommendationFeatureKind
{
    Tag = 0,
    Studio = 1,
    VoiceActor = 2,
}

public enum RecommendationAdjustment
{
    Reduce = -1,
    Like = 1,
}

public enum RecommendationEvidenceSource
{
    Unknown,
    Completed,
    Watching,
    Following,
    PlanToWatch,
    Dropped,
    NotInterested,
    PersonalRating,
    Browsing,
    CatchUpPlan,
    EpisodeProgress,
    ExplicitAttitude,
}

internal sealed record RecommendationSignal(
    RecommendationEvidenceSource Source,
    double Weight);

public sealed record RecommendationFeaturePreference(
    RecommendationFeatureKind Kind,
    string Key,
    string DisplayName,
    RecommendationAdjustment Adjustment,
    DateTimeOffset UpdatedAt,
    bool Invalid = false)
{
    public string StateDisplayName => Invalid ? DisplayName + "（已失效）" : DisplayName;
}

public sealed record RecommendationHiddenAnime(
    int AnimeId,
    string Title,
    DateTimeOffset HiddenAt)
{
    public string HiddenAtText => $"{HiddenAt.ToLocalTime():yyyy/M/d HH:mm} 隐藏";
}

public sealed record RecommendationFeature(
    RecommendationFeatureKind Kind,
    string Key,
    string DisplayName)
{
    // 标签身份保留全半角差异；口味模型的内容匹配会另外折叠全半角。
    internal static string TagKey(string name) => name.Trim().Normalize().ToUpperInvariant();

    internal static RecommendationFeature FromTag(string name) =>
        new(RecommendationFeatureKind.Tag, TagKey(name), name.Trim());

    internal static RecommendationFeature FromStudio(Studio studio) =>
        new(RecommendationFeatureKind.Studio, studio.ID.ToString(CultureInfo.InvariantCulture), studio.Name);

    internal static RecommendationFeature FromVoiceActor(VoiceActor actor) =>
        new(RecommendationFeatureKind.VoiceActor, actor.VoiceActorId.ToString(CultureInfo.InvariantCulture), actor.Name);

    // 仍允许主动挑选国家、形式、改编来源，但不把这些属性当作题材相似度。
    internal bool IsAttribute { get; init; }

    public string KindText => Kind switch
    {
        RecommendationFeatureKind.Tag => "标签",
        RecommendationFeatureKind.Studio => "制作方",
        _ => "声优",
    };
}

public sealed record RecommendationEvidence(
    int AnimeId,
    string Title,
    double Contribution,
    RecommendationEvidenceSource Source = RecommendationEvidenceSource.Unknown)
{
    internal string Action => Source switch
    {
        RecommendationEvidenceSource.Completed => "看完",
        RecommendationEvidenceSource.Watching => "在追",
        RecommendationEvidenceSource.Following => "关注",
        RecommendationEvidenceSource.PlanToWatch => "计划观看",
        RecommendationEvidenceSource.PersonalRating => "评过分",
        RecommendationEvidenceSource.ExplicitAttitude => Contribution > 0 ? "喜欢" : "不喜欢",
        RecommendationEvidenceSource.Browsing => "浏览过",
        RecommendationEvidenceSource.CatchUpPlan => "列入补番计划",
        RecommendationEvidenceSource.EpisodeProgress => "看过几集",
        _ => "记录过",
    };

    internal string Example => Source == RecommendationEvidenceSource.PersonalRating
        ? $"《{Title}》（评分{(Contribution > 0 ? "加分" : "减分")}）"
        : $"{Action}《{Title}》";
}

public sealed record RecommendationFeatureProfile(
    RecommendationFeature Feature,
    double InferredScore,
    RecommendationAdjustment? Adjustment,
    IReadOnlyList<RecommendationEvidence> Evidence,
    bool IsSavedTag = false)
{
    // 仅用于分配有限的检索入口。正向评分贡献已经按系列、同类特征数分摊。
    [System.Text.Json.Serialization.JsonInclude]
    internal double RatingSupport { get; init; }

    public double EffectiveScore => Adjustment switch
    {
        RecommendationAdjustment.Like => Math.Max(0, InferredScore) + 6,
        RecommendationAdjustment.Reduce => Math.Min(0, InferredScore) - 6,
        _ => InferredScore,
    };

    public bool IsActiveForRecommendation => EffectiveScore > 0.25;

    internal int ExplicitPriority => Adjustment == RecommendationAdjustment.Like ? 2 : IsSavedTag ? 1 : 0;

    // 正反题材票抵消时，单个标签不是偏好；仍可用它找齐候选，再核对组合。
    internal bool HasPositiveExample => Feature.Kind == RecommendationFeatureKind.Tag
        && Adjustment != RecommendationAdjustment.Reduce
        && Evidence.Any(e => e.Source == RecommendationEvidenceSource.ExplicitAttitude && e.Contribution > 0);

    public string DirectionText => Adjustment switch
    {
        RecommendationAdjustment.Like => "喜欢 · 手动",
        RecommendationAdjustment.Reduce => "减少 · 手动",
        _ when IsSavedTag && EffectiveScore > 0 => "收藏的标签",
        _ when Math.Abs(EffectiveScore) <= 0.25 && Evidence.Any(e => e.Contribution > 0)
            && Evidence.Any(e => e.Contribution < 0) => "感受不一",
        _ when EffectiveScore > 0.25 => "推测感兴趣",
        _ when EffectiveScore < -0.25 => "减少 · 自动",
        _ => "无偏好",
    };

    [System.Text.Json.Serialization.JsonIgnore]
    public string EvidenceText => IsSavedTag && Evidence.Count == 0
        ? "你收藏了这个标签"
        : Evidence.Count == 0
        ? "你手动设置的"
        : string.Join(" · ", Evidence.Select(item => item.Example));
}

public sealed record RecommendationReason(
    RecommendationFeature Feature,
    double Contribution,
    bool IsReduction,
    string Text);

public sealed record RecommendationItem(
    Anime Anime,
    double Score,
    IReadOnlyList<RecommendationReason> Reasons,
    bool IsPersonalized,
    bool IsRecent)
{
    public string PrimaryReason => Reasons.FirstOrDefault(reason => !reason.IsReduction)?.Text ?? "换个口味";

    public string ReasonSummary => string.Join(
        "；",
        Reasons.Select(reason => reason.Text));

    private string AgeText => Anime.AirDate is null && Anime.SeasonYear <= 0 ? "年代未知" : IsRecent ? "近三年" : "较早作品";

    public string Metadata => Anime.Score is > 0
        ? $"评分 {Anime.Score:F1} · {AgeText}"
        : AgeText;
}

/// <summary>本轮纳入统计的作品数，不把评分和习惯折算成用户的表态。</summary>
public sealed record RecommendationOverview(
    int Completed, int Liked, int Neutral, int Disliked, int Labels, int WithContent, bool UsesCombinations);

public sealed record RecommendationSnapshot(
    int SchemaVersion,
    DateTimeOffset GeneratedAt,
    bool IsPersonalized,
    IReadOnlyList<RecommendationItem> Items,
    IReadOnlyList<RecommendationFeatureProfile>? RoundProfile = null,
    bool HasMore = false)
{
    public const int CurrentSchemaVersion = 17;
    public RecommendationOverview? Overview { get; init; }

    // 仅本机推荐缓存续页用。不包含作品或系列 ID、原始评分、个人设置和浏览时间。
    [System.Text.Json.Serialization.JsonInclude]
    internal TasteBasis? RoundTaste { get; init; }
}

// 每个系列内相同题材集合合成一项。三态贡献、发现用的净票和近期兴趣分别计算。
internal sealed record TastePoint(string[] Tags, double Positive, double Neutral, double Negative,
    double Support, double Signed, double Inferred, double Recent);

internal sealed record TasteBasis(TastePoint[][] Groups, double Hint, Dictionary<string, double>? RatingEffects = null,
    Dictionary<int, double>? PremiereEffects = null)
{
    // 换一批时核对完整判断依据。看过同一部作品后自然流逝的时间不是一次偏好修改。
    internal static bool SameSignals(TasteBasis? a, TasteBasis? b)
    {
        if (a is null || b is null) return a == b;
        if (a.Hint != b.Hint || a.Groups.Length != b.Groups.Length) return false;
        static bool Same<TKey>(Dictionary<TKey, double>? x, Dictionary<TKey, double>? y) where TKey : notnull =>
            x is null || y is null ? x == y :
            x.Count == y.Count && x.All(p => y.TryGetValue(p.Key, out var value) && p.Value == value);
        if (!Same(a.RatingEffects, b.RatingEffects) || !Same(a.PremiereEffects, b.PremiereEffects)) return false;
        for (int i = 0; i < a.Groups.Length; i++)
        {
            if (a.Groups[i].Length != b.Groups[i].Length) return false;
            for (int j = 0; j < a.Groups[i].Length; j++)
            {
                var x = a.Groups[i][j];
                var y = b.Groups[i][j];
                if (x.Positive != y.Positive || x.Neutral != y.Neutral || x.Negative != y.Negative
                    || x.Signed != y.Signed || x.Support != y.Support || x.Inferred != y.Inferred
                    || (x.Recent > 0) != (y.Recent > 0) || !x.Tags.AsSpan().SequenceEqual(y.Tags))
                    return false;
            }
        }
        return true;
    }
}

public sealed record RecommendationGeneration(
    RecommendationSnapshot Snapshot,
    IReadOnlyList<RecommendationFeatureProfile> Profile);

public sealed record RecommendationPageBatch(
    RecommendationSnapshot Snapshot,
    IReadOnlyList<RecommendationItem> Items);

internal sealed record RecommendationSeed(
    int AnimeId,
    string Title,
    double Weight,
    IReadOnlyList<RecommendationSignal>? Signals = null);

internal sealed record RecommendationReference(int AnimeId, string Title,
    IReadOnlyList<RecommendationFeature> Features, IReadOnlyList<int> RelatedIds, double? PublicScore = null,
    int? PremiereYear = null);

internal sealed record RecommendationPreview(IReadOnlyList<RecommendationFeature> Tags, IReadOnlyList<string> Prequels);

internal sealed record RecommendationCandidate(
    Anime Anime,
    IReadOnlyList<RecommendationFeature> Features,
    DateOnly? PartialDateEnd = null)
{
    internal bool IsDiscovery { get; init; }
    internal long RatingCount { get; init; }
    internal int[] PrequelIds { get; init; } = [];

    internal static bool IsRecentSince(Anime anime, DateOnly boundary, DateOnly? partialDateEnd = null)
    {
        if ((anime.AirDate ?? partialDateEnd) is { } date) return date >= boundary;
        if (anime.SeasonYear is < 1 or > 9999) return false;
        if (anime.SeasonYear != boundary.Year) return anime.SeasonYear > boundary.Year;
        // 只有季度或年份时按已知精度比较，跨过分界的那一季仍可进入近作。
        return anime.SeasonMonth is not (1 or 4 or 7 or 10) || anime.SeasonMonth + 2 >= boundary.Month;
    }
}
