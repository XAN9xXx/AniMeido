using AniMeido.Contracts.Models;
using AniMeido.Contracts.PersonalAnime;

namespace AniMeido.Plugin.Bangumi;

internal sealed record TransferRow(int Id,int Subject,string Title,DateOnly? Air);
internal sealed record TransferPage(TransferRow[] Rows,int? Next,int Skipped);
internal sealed record TransferPreview(TransferRow Row,LocalMark Local,RemoteMark? Remote,SyncStamp? Last);
internal sealed record TransferChoice(bool Status,bool Score,AnimeTrackingStatus? ImportAs,int? PushAs,bool Episodes=false);
internal sealed class PreviewChangedException():InvalidOperationException("预览后数据发生变化，请重新核对。");
internal sealed class TransferService(IPersonalAnimeDataGateway gateway,AccountClient account,MappingClient mapping,SyncBook book)
{
    internal async Task<TransferPage> PageAsync(bool import,Tokens tokens,string user,int cursor,CancellationToken ct)
    {
        if(import)
        {
            var page=await account.CollectionsAsync(tokens,user,0,cursor,ct);
            var matches=await mapping.MatchAsync(page.Items.Select(r=>r.Id),true,ct);
            var rows=page.Items.Where(r=>matches.ContainsKey(r.Id)).Select(r=>new TransferRow(matches[r.Id],r.Id,r.Title,null)).ToArray();
            return new(rows,page.HasNext?cursor+page.Items.Length:null,page.Items.Length-rows.Length);
        }
        const int limit=24;
        var marked=await gateway.QuerySelectionAsync(new(Limit:limit){AfterTrackingId=cursor},ct);
        if(marked.Count>limit || marked.Any(r=>r.AnimeId<=cursor) || !marked.Select(r=>r.AnimeId).SequenceEqual(marked.Select(r=>r.AnimeId).Distinct().Order()))
            throw new InvalidDataException("主程序不支持标记分页，请更新验收版。");
        var candidates=marked.Where(x=>x.TrackingStatus is AnimeTrackingStatus.Watching or AnimeTrackingStatus.PlanToWatch or
            AnimeTrackingStatus.Completed or AnimeTrackingStatus.Following or AnimeTrackingStatus.Dropped).ToArray();
        var match=await mapping.MatchAsync(candidates.Select(r=>r.AnimeId),false,ct);
        var info=await mapping.InfoAsync(match.Keys,ct);
        var output=new List<TransferRow>();
        foreach(var r in candidates)
        {
            if(!match.TryGetValue(r.AnimeId,out var sid))continue;
            var work=info.GetValueOrDefault(r.AnimeId);
            output.Add(new(r.AnimeId,sid,string.IsNullOrWhiteSpace(work?.Title)?r.Title:work.Title,work?.Air));
        }
        return new([..output],marked.Count==limit?marked[^1].AnimeId:null,marked.Count-output.Count);
    }

    internal async Task<TransferPreview> PreviewAsync(Tokens tokens,string user,TransferRow row,CancellationToken ct)
    {
        var ctx=await gateway.BuildContextAsync(new("核对一部作品的收藏状态和评分",[row.Id],
            PersonalAnimeDataCategory.Tracking|PersonalAnimeDataCategory.PersonalRating),ct);
        var item=ctx.Items.Single(x=>x.AnimeId==row.Id);
        var remote=await account.FindMarkAsync(tokens,user,row.Subject,ct);
        return new(row,new(item.TrackingStatus,item.PersonalRating),remote,book.Find(row.Id,row.Subject));
    }

    internal async Task<int> ProgressAsync(TransferRow row,CancellationToken ct)
    {
        var ctx=await gateway.BuildContextAsync(new("核对本地播放到的集数",[row.Id],PersonalAnimeDataCategory.PlansAndProgress),ct);
        return ctx.Items.Single(x=>x.AnimeId==row.Id).Progress?.CurrentEpisode??0;
    }

    internal async Task ApplyEpisodesAsync(Tokens tokens,string user,TransferPreview preview,int current,int offset,EpisodeMark[] selected,CancellationToken ct)
    {
        if(selected.Length==0)return;
        var row=preview.Row;
        var map=await mapping.MatchAsync([row.Id],false,ct);
        if(map.GetValueOrDefault(row.Id)!=row.Subject || await ProgressAsync(row,ct)!=current)throw new PreviewChangedException();
        var fresh=await PreviewAsync(tokens,user,row,ct);
        if(fresh.Local.Status!=preview.Local.Status || fresh.Remote==null || fresh.Remote.Type!=preview.Remote?.Type)throw new PreviewChangedException();
        var page=await account.EpisodesAsync(tokens,row.Subject,offset,ct,true);
        if(!selected.All(ep=>ep.CanMarkWatched(current)&&page.Items.Contains(ep)))throw new PreviewChangedException();
        book.Begin(new(row.Id,row.Subject,row.Title,row.Air,"分集","标为看过："+string.Join("、",selected.Select(ep=>ep.Label)),offset));
        await SendOnceAsync(row.Id,()=>account.MarkWatchedAsync(tokens,row.Subject,selected.Select(ep=>ep.Id).ToArray(),ct));
        book.Finish(row.Id);
    }

    internal static bool Refused(HttpRequestException e)=>e.StatusCode is System.Net.HttpStatusCode.Unauthorized
        or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests;
    private async Task SendOnceAsync(int id,Func<Task> send)
    {
        try{await send();}
        catch(HttpRequestException e) when(Refused(e)){book.Finish(id);throw;}
    }

    internal async Task ApplyAsync(bool import,Tokens tokens,string user,TransferPreview preview,TransferChoice choice,CancellationToken ct)
    {
        if(!choice.Status && !choice.Score)return;
        var row=preview.Row;
        var mapped=await mapping.MatchAsync([row.Id],false,ct);
        if(mapped.GetValueOrDefault(row.Id)!=row.Subject)throw new PreviewChangedException();
        var current=await PreviewAsync(tokens,user,row,ct);
        var before=current.Remote;
        if(current.Local!=preview.Local || before?.Type!=preview.Remote?.Type || before?.Rate!=preview.Remote?.Rate ||
            before?.Private!=preview.Remote?.Private || current.Last!=preview.Last)throw new PreviewChangedException();
        var local=current.Local;
        var target=TransferRules.RemoteType(local.Status,row.Air,DateOnly.FromDateTime(DateTime.Today));
        if(import)
        {
            if(before==null)throw new PreviewChangedException();
            var changes=new List<PersonalAnimeChange>();
            if(choice.Status)
            {
                var s=choice.ImportAs;
                if(s is not (AnimeTrackingStatus.Following or AnimeTrackingStatus.PlanToWatch or AnimeTrackingStatus.Watching or
                    AnimeTrackingStatus.Completed or AnimeTrackingStatus.Dropped))throw new ArgumentException("请选择本地标记。");
                changes.Add(new(Guid.NewGuid().ToString("N"),PersonalAnimeChangeKind.SetTrackingStatus,row.Id,row.Title,"从 Bangumi 导入",TrackingStatus:s));
                local=local with{Status=s};
            }
            if(choice.Score)
            {
                var value=before.Rate==0?(double?)null:before.Rate;
                changes.Add(new(Guid.NewGuid().ToString("N"),PersonalAnimeChangeKind.SetPersonalRating,row.Id,row.Title,"从 Bangumi 导入"){Rating=value});
                local=local with{Rating=value};
            }
            book.Begin(new(row.Id,row.Subject,row.Title,row.Air,"导入",string.Join("；",new[]{choice.Status?$"本地标记：{TransferRules.LocalLabel(local.Status)}":null,choice.Score?$"本地评分：{local.Rating??0}":null}.OfType<string>())));
            var result=await gateway.ApplyChangesAsync(new("AniMeido.Plugin.Bangumi",changes),ct);
            if(result.Results.Count!=changes.Count || result.Results.Any(r=>!r.Applied))throw new InvalidOperationException("部分变更未确认。");
            book.Put(row.Id,new(row.Subject,local,before.Type,before.Rate,true,true,
                TransferRules.RemoteType(local.Status,row.Air,DateOnly.FromDateTime(DateTime.Today))));
        }
        else
        {
            if(target is null && (local.Status!=AnimeTrackingStatus.Watching || row.Air.HasValue || choice.PushAs is not (1 or 3)))throw new ArgumentException();
            target??=choice.PushAs;
            if(choice.Status && choice.PushAs!=target)throw new PreviewChangedException();
            var fields=TransferRules.Push(local,target!.Value,current.Last,before?.Type,before?.Rate);
            if((choice.Status && !fields.Status)||(choice.Score && !fields.Score))throw new PreviewChangedException();
            int type=choice.Status?target.Value:before?.Type??throw new ArgumentException("新建远端收藏需要状态。");
            int rate=choice.Score?TransferRules.Score(local.Rating):before?.Rate??0;
            book.Begin(new(row.Id,row.Subject,row.Title,row.Air,"推送",string.Join("；",new[]{choice.Status?$"Bangumi 标记：{AccountClient.CollectionFilters[type]}":null,choice.Score?$"Bangumi 评分：{rate}":null}.OfType<string>())));
            await SendOnceAsync(row.Id,()=>before==null?account.CreatePrivateAsync(tokens,row.Subject,type,rate,ct):
                account.EditAsync(tokens,row.Subject,before,before with{Type=type,Rate=rate},ct));
            var old=current.Last;
            book.Put(row.Id,new(row.Subject,new(choice.Status?local.Status:old?.Local.Status,choice.Score?local.Rating:old?.Local.Rating),
                choice.Status?type:old?.RemoteType??type,choice.Score?rate:old?.RemoteRate??rate,
                choice.Status||old?.StatusTracked==true,choice.Score||old?.RatingTracked==true,choice.Status?target:old?.ProjectedType));
        }
        book.Finish(row.Id);
    }
}
