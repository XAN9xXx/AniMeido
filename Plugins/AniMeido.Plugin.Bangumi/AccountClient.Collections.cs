using System.Net.Http.Headers;
using System.Text.Json;

namespace AniMeido.Plugin.Bangumi;

internal sealed record CollectionItem(string Title, Uri? Cover, string Status, string Rating,int Id,RemoteMark Mark);
internal sealed record RemoteMark(int Type,int Rate,string Comment,string[] Tags,bool Private)
{
    internal bool HasEdits(RemoteMark draft)=>Type!=draft.Type || Rate!=draft.Rate || Private!=draft.Private ||
        Comment!=draft.Comment || !Tags.SequenceEqual(draft.Tags);
}
internal sealed record CollectionPage(int Total, CollectionItem[] Items, bool HasNext);

internal sealed partial class AccountClient
{
    internal const int PageSize = 12;
    internal static readonly string[] CollectionFilters = ["全部","想看","看过","在看","搁置","抛弃"];

    internal async Task<CollectionPage> CollectionsAsync(Tokens tokens, string username, int filter, int offset, CancellationToken ct)
    {
        if (filter is < 0 or > 5 || offset < 0 || string.IsNullOrWhiteSpace(username) || username is "." or "..")
            throw new ArgumentException("收藏查询参数无效。");
        var path = $"https://api.bgm.tv/v0/users/{Uri.EscapeDataString(username)}/collections?subject_type=2&limit={PageSize}&offset={offset}";
        if (filter != 0) path += $"&type={filter}";
        using var request = new HttpRequestMessage(HttpMethod.Get,path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",tokens.Access);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        response.EnsureSuccessStatusCode();
        // 收藏页含作品摘要，不能套用身份和令牌响应的小容量上限。
        await response.Content.LoadIntoBufferAsync(512 * 1024,timeout.Token);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(timeout.Token));
        var total=doc.RootElement.GetProperty("total").GetInt32();
        var data=doc.RootElement.GetProperty("data");
        if (total < 0 || data.GetArrayLength() > PageSize) throw new InvalidDataException();
        var items=new List<CollectionItem>();
        foreach(var row in data.EnumerateArray())
        {
            var id=row.GetProperty("subject_id").GetInt32();
            var hasSubject=row.TryGetProperty("subject",out var subject) && subject.ValueKind==JsonValueKind.Object;
            string title=$"条目 {id}";
            Uri? cover=null;
            if (hasSubject)
            {
                title=StringField(subject,"name_cn") ?? StringField(subject,"name") ?? title;
                if (subject.TryGetProperty("images",out var images) && images.ValueKind==JsonValueKind.Object &&
                    Uri.TryCreate(StringField(images,"medium"), UriKind.Absolute,out var link) &&
                    link.Scheme=="https" && link.Host=="lain.bgm.tv" && link.IsDefaultPort && link.UserInfo.Length==0)
                    cover=link;
            }
            var type=row.GetProperty("type").GetInt32();
            var rate=row.GetProperty("rate").GetInt32();
            items.Add(new(title,cover,type is >=1 and <=5 ? CollectionFilters[type] : "已收藏",
                rate is >=1 and <=10 ? $"我的评分 {rate}" : "",id,ReadMark(row)));
        }
        return new(total,[..items],items.Count!=0 && (long)offset+items.Count<total);
    }

    private static string? StringField(JsonElement obj,string key) =>
        obj.TryGetProperty(key,out var v) && v.ValueKind==JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString() : null;
}
