namespace AniMeido.Plugin.Base.Models;

internal static class PlanPriorityText
{
    // 两端都以优先级的存储值作为选择框索引。
    internal static IReadOnlyList<string> Choices { get; } = ["低", "普通", "高", "最高"];

    internal static string For(AnimePlanPriority priority)
        => Choices[Enum.IsDefined(priority) ? (int)priority : (int)AnimePlanPriority.Low];
}
