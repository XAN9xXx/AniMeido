namespace AniMeido.Plugin.Base.Models;

internal sealed record PendingReviewRow(PendingReviewItem Item)
{
    internal static string TargetTitle(PendingReviewItem item) => item.MergedIntoTitle ?? "另一部作品";

    public string ExplanationText => Item.Reason switch
    {
        "not_found" => "番剧资料里找不到这部作品，所以没有封面和简介。",
        "deactivated" => "这部作品已从番剧资料中移除，通常是重复或录错的条目。",
        "merged_conflict" => $"番剧资料把它和《{TargetTitle(Item)}》合并成了一部，两边都有你的记录。",
        _ => "在新的番剧资料里，它和你记录过的另一部作品是同一部，两边都有你的记录。",
    };

    public string PrimaryActionText => Item.HasKnownTarget ? $"合并到《{TargetTitle(Item)}》"
        : Item.PicksFromOwnRecords ? "选择要合并到的作品…" : "选择对应的番剧…";

    public string RecordsText
    {
        get
        {
            var records = Item.Records;
            var parts = new List<string>();
            if (records.HasTracking) parts.Add("追番状态");
            if (records.HasProgress) parts.Add("观看进度");
            if (records.HasPlan) parts.Add("计划");
            if (records.HasArchive) parts.Add("档案");
            if (records.Entries is > 0 and var entries) parts.Add($"{entries} 条感想");
            if (records.Screenshots is > 0 and var screenshots) parts.Add($"{screenshots} 张截图");
            if (records.HasTags) parts.Add("个人标签");
            if (records.HasWorkPreferences) parts.Add("作品偏好");
            return parts.Count == 0 ? "你只浏览过这部作品，没有其他记录。" : "你的记录：" + string.Join("、", parts);
        }
    }
}
