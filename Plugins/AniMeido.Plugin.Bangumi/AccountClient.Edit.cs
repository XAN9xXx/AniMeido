using System.Net.Http.Json;
using System.Text.Json;
using System.Net.Http.Headers;

namespace AniMeido.Plugin.Bangumi;

internal sealed record EpisodeMark(int Id,string Label,int Type,double Number=0,int Category=-1)
{
    // 当前播放到第 N 集不等于前 N 集全部看完；此处只筛候选，用户还要逐集勾选。
    internal bool CanMarkWatched(int current)=>Id>0 && Category==0 && Number>=1 && Number<=current &&
        Math.Truncate(Number)==Number && Type is 0 or 1;
}
internal sealed record EpisodePage(EpisodeMark[] Items,bool HasNext);
internal sealed partial class AccountClient
{
    internal static RemoteMark ReadMark(JsonElement obj) => new(obj.GetProperty("type").GetInt32(),
        obj.GetProperty("rate").GetInt32(),StringField(obj,"comment")??"",
        obj.TryGetProperty("tags",out var tags) && tags.ValueKind==JsonValueKind.Array
            ? tags.EnumerateArray().Select(t=>t.GetString()??"").ToArray() : [],
        obj.TryGetProperty("private",out var privacy) && privacy.ValueKind==JsonValueKind.True);

    internal async Task<RemoteMark?> FindMarkAsync(Tokens tokens,string username,int id,CancellationToken ct)
    {
        if(id<=0 || string.IsNullOrWhiteSpace(username) || username is "." or "..")throw new ArgumentException();
        try
        {
            using var doc=await ReadJsonAsync(tokens,$"/v0/users/{Uri.EscapeDataString(username)}/collections/{id}",ct);
            if(doc.RootElement.GetProperty("subject_id").GetInt32()!=id || doc.RootElement.GetProperty("subject_type").GetInt32()!=2)
                throw new InvalidDataException("收藏身份不符。");
            return ReadMark(doc.RootElement);
        }
        catch(HttpRequestException e) when(e.StatusCode==System.Net.HttpStatusCode.NotFound){return null;}
    }
    internal Task CreatePrivateAsync(Tokens tokens,int id,int type,int rate,CancellationToken ct)
    {
        if(id<=0 || type is <1 or >5 || rate is <0 or >10)throw new ArgumentOutOfRangeException(nameof(id));
        return WriteAsync(tokens,HttpMethod.Post,$"/v0/users/-/collections/{id}",new{type,rate,@private=true},ct);
    }

    internal async Task EditAsync(Tokens tokens,int id,RemoteMark before,RemoteMark after,CancellationToken ct)
    {
        if (id<=0 || after.Type is <1 or >5 || after.Rate is <0 or >10 ||
            after.Tags.Any(t=>string.IsNullOrWhiteSpace(t)||t.Any(char.IsWhiteSpace))) throw new ArgumentException();
        var diff=new Dictionary<string,object>();
        if (after.Type!=before.Type) diff["type"]=after.Type;
        if (after.Rate!=before.Rate) diff["rate"]=after.Rate;
        if (after.Comment!=before.Comment) diff["comment"]=after.Comment;
        if (!after.Tags.SequenceEqual(before.Tags)) diff["tags"]=after.Tags;
        if (after.Private!=before.Private) diff["private"]=after.Private;
        if (diff.Count>0) await WriteAsync(tokens,HttpMethod.Patch,$"/v0/users/-/collections/{id}",diff,ct);
    }
    internal async Task<EpisodePage> EpisodesAsync(Tokens tokens,int id,int offset,CancellationToken ct,bool regularOnly=false)
    {
        if(id<=0 || offset<0) throw new ArgumentException();
        using var doc=await ReadJsonAsync(tokens,$"/v0/users/-/collections/{id}/episodes?limit=24&offset={offset}"+(regularOnly?"&episode_type=0":""),ct);
        var root=doc.RootElement;
        var rows=root.GetProperty("data").EnumerateArray().Select(row=>{
            var ep=row.GetProperty("episode");
            var sort=ep.GetProperty("sort").GetRawText();
            string title=StringField(ep,"name_cn")??StringField(ep,"name")??"";
            return new EpisodeMark(ep.GetProperty("id").GetInt32(),$"{sort}  {title}".TrimEnd(),row.GetProperty("type").GetInt32(),ep.GetProperty("sort").GetDouble(),ep.TryGetProperty("type",out var category)?category.GetInt32():-1);
        }).ToArray();
        return new(rows,rows.Length!=0 && (long)offset+rows.Length<root.GetProperty("total").GetInt32());
    }
    internal Task MarkWatchedAsync(Tokens tokens,int subject,int[] ids,CancellationToken ct)
    {
        if(subject<=0 || ids.Length is <1 or >24 || ids.Any(i=>i<=0) || ids.Distinct().Count()!=ids.Length)throw new ArgumentException();
        return WriteAsync(tokens,HttpMethod.Patch,$"/v0/users/-/collections/{subject}/episodes",new{episode_id=ids,type=2},ct);
    }
    internal Task SetEpisodeAsync(Tokens tokens,int episodeId,int type,CancellationToken ct)
    {
        if(episodeId<=0 || type is <0 or >3) throw new ArgumentException();
        return WriteAsync(tokens,HttpMethod.Put,$"/v0/users/-/collections/-/episodes/{episodeId}",new{type},ct);
    }
    private async Task WriteAsync(Tokens tokens,HttpMethod method,string path,object payload,CancellationToken ct)
    {
        using var req=new HttpRequestMessage(method,"https://api.bgm.tv"+path){Content=JsonContent.Create(payload)};
        req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",tokens.Access);
        using var res=await http.SendAsync(req,ct);
        res.EnsureSuccessStatusCode();
    }
    private async Task<JsonDocument> ReadJsonAsync(Tokens tokens,string path,CancellationToken ct)
    {
        using var req=new HttpRequestMessage(HttpMethod.Get,"https://api.bgm.tv"+path);
        req.Headers.Authorization=new("Bearer",tokens.Access);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var res=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        res.EnsureSuccessStatusCode();
        await res.Content.LoadIntoBufferAsync(1024*1024,timeout.Token);
        return await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(timeout.Token),cancellationToken:timeout.Token);
    }
}
