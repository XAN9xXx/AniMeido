using System.Text.Json;

namespace AniMeido.Plugin.Bangumi;

internal sealed record WorkInfo(string Title,DateOnly? Air);
internal sealed class MappingClient(HttpClient http)
{
    private const string Origin="https://api.animeido.com:38443";
    private async Task<JsonDocument> GetAsync(string path,CancellationToken ct)
    {
        // 资料服务仅接收作品编号，不传个人评分、状态或 Bearer 凭据。
        using var req=new HttpRequestMessage(HttpMethod.Get,Origin+path);
        req.Headers.TryAddWithoutValidation("User-Agent","XAN9xXx/AniMeido/3.0.1 (https://github.com/XAN9xXx/AniMeido)");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var res=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        res.EnsureSuccessStatusCode();
        await res.Content.LoadIntoBufferAsync(1024*1024,timeout.Token);
        return await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(timeout.Token),cancellationToken:timeout.Token);
    }

    internal static Dictionary<int,int> Reverse(JsonElement data)
    {
        var result=new Dictionary<int,int>();
        foreach(var row in data.GetProperty("items").EnumerateArray())
        {
            if(row.GetProperty("status").GetString()!="active")continue;
            var ids=row.GetProperty("sourceIds");
            if(ids.GetArrayLength()==1 && int.TryParse(ids[0].GetString(),out var subject) && subject>0)
                result.Add(row.GetProperty("publicId").GetInt32(),subject);
        }
        return result;
    }

    internal async Task<Dictionary<int,int>> MatchAsync(IEnumerable<int> input,bool fromBangumi,CancellationToken ct)
    {
        var ids=input.Where(i=>i>0).Distinct().ToArray();
        if(ids.Length==0)return [];
        if(ids.Length>50)throw new ArgumentOutOfRangeException(nameof(input));
        Dictionary<int,int> forward=[];
        if(fromBangumi)
        {
            using var response=await GetAsync("/v1/mapping/work?source=bangumi&ids="+string.Join(',',ids),ct);
            foreach(var x in response.RootElement.GetProperty("items").EnumerateArray())
                if(x.GetProperty("status").GetString()=="active" && int.TryParse(x.GetProperty("sourceId").GetString(),out var sid)
                    && ids.Contains(sid) && x.GetProperty("publicId").TryGetInt32(out var pid) && pid>0) forward[sid]=pid;
            ids=forward.Values.Distinct().ToArray();
            if(ids.Length==0)return [];
        }
        using var reverse=await GetAsync("/v1/mapping/work?source=bangumi&publicIds="+string.Join(',',ids),ct);
        var unique=Reverse(reverse.RootElement);
        return fromBangumi ? forward.Where(x=>unique.GetValueOrDefault(x.Value)==x.Key).ToDictionary()
            : unique.Where(x=>ids.Contains(x.Key)).ToDictionary();
    }
    internal async Task<Dictionary<int,WorkInfo>> InfoAsync(IEnumerable<int> ids,CancellationToken ct)
    {
        var list=ids.Distinct().ToArray();
        if(list.Length==0)return [];
        using var doc=await GetAsync("/v1/works?ids="+string.Join(',',list),ct);
        return doc.RootElement.GetProperty("items").EnumerateArray().ToDictionary(x=>x.GetProperty("id").GetInt32(),x=>{
            var names=x.GetProperty("names").EnumerateArray().ToArray();
            var best=names.OrderByDescending(n=>n.TryGetProperty("lang",out var lang) && lang.GetString()?.StartsWith("zh",StringComparison.OrdinalIgnoreCase)==true)
                .Select(n=>n.GetProperty("text").GetString()).FirstOrDefault(n=>!string.IsNullOrWhiteSpace(n));
            return new WorkInfo(best??"",x.TryGetProperty("firstDate",out var date) && DateOnly.TryParseExact(date.GetString(),"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var air)?air:null);
        });
    }
}
