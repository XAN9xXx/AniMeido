using System.Text.Json.Serialization;

namespace AniMeido.Plugin.Base.Models;

/// <summary>用户对整部作品的态度。没有表态用 null，不能用无感代替。</summary>
public enum WorkAttitude { Dislike = -1, Neutral = 0, Like = 1 }

/// <summary>在没有明确表态和个人评分时，怎样看待“看完”。</summary>
public enum CompletionHabit { Reference = 0, UsuallyLike = 1, Ignore = 2 }

internal static class PersonalRatingScale
{
    public static bool IsHalfPoint(double score)
        => score is >= 0.5 and <= 10 && double.IsInteger(score * 2);
}

/// <summary>个人选择的看完习惯和评分分界。没有设置的分界不用于判断态度。</summary>
public readonly record struct PreferenceHabits(
    CompletionHabit Completion = CompletionHabit.Reference,
    double? LikeFrom = null,
    double? DislikeThrough = null)
{
    public void Validate()
    {
        if (!Enum.IsDefined(Completion))
            throw new ArgumentOutOfRangeException(nameof(Completion));
        ValidateThreshold(LikeFrom, nameof(LikeFrom));
        ValidateThreshold(DislikeThrough, nameof(DislikeThrough));
        if (LikeFrom <= DislikeThrough)
            throw new ArgumentException("喜欢的最低分要高于不喜欢的最高分。");
    }

    private static void ValidateThreshold(double? value, string name)
    {
        if (value is { } score && !PersonalRatingScale.IsHalfPoint(score))
            throw new ArgumentOutOfRangeException(name, "评分分界应为 0.5 到 10 之间的半分值。");
    }
}

/// <summary>态度和是否参与偏好推断是两个独立选择。</summary>
public readonly record struct WorkPreference(
    [property: JsonRequired] WorkAttitude? Attitude = null,
    [property: JsonRequired] bool ExcludeFromLearning = false)
{
    public void Validate()
    {
        if (Attitude is { } attitude && !Enum.IsDefined(attitude))
            throw new ArgumentOutOfRangeException(nameof(Attitude));
    }
}

/// <summary>同一次读取中的用户选择。不含客户端推断的画像。</summary>
public sealed record PreferenceSnapshot(PreferenceHabits Habits, IReadOnlyDictionary<int, WorkPreference> Works);
