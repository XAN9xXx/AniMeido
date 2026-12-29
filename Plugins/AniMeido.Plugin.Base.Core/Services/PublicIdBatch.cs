using System.Text.Json;

namespace AniMeido.Plugin.Base.Services;

internal sealed class PublicIdBatch(int[] ids)
{
    internal static IEnumerable<PublicIdBatch> Split(IEnumerable<int> ids) =>
        ids.Distinct().Order().Chunk(100).Select(batch => new PublicIdBatch(batch));

    internal string Query => string.Join(',', ids);

    // 响应顺序不固定，但每个请求 ID 必须且只能出现一次。
    internal bool Covers<T>(IReadOnlyCollection<T> items, Func<T, int> identity)
    {
        if (items.Count != ids.Length) return false;
        var remaining = ids.ToHashSet();
        return items.All(item => remaining.Remove(identity(item)));
    }
}

internal sealed class PublicIdPage<T>
{
    public List<T> Items { get; set; } = [];
}

internal sealed record BangumiIdMapping(JsonElement SourceId, int? PublicId, string Status)
{
    // 来源 ID 在旧版响应中可能是数字，也可能是字符串。
    internal int OriginalId => MigrationInput.Id(SourceId.ValueKind == JsonValueKind.String
        ? SourceId.GetString() : SourceId.GetRawText());

    internal bool IsValid => Status switch
    {
        "active" or "merged" => PublicId is > 0,
        "not_found" or "deactivated" => true,
        _ => false,
    };
}
