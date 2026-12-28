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
    internal Task<TransferPage> PageAsync(bool import, Tokens tokens, string user, int cursor, CancellationToken ct)
        => import ? ImportPageAsync(tokens, user, cursor, ct) : PushPageAsync(cursor, ct);

    private async Task<TransferPage> ImportPageAsync(Tokens tokens, string user, int offset, CancellationToken ct)
    {
        var page = await account.CollectionsAsync(tokens, user, 0, offset, ct);
        var matches = await mapping.MatchAsync(page.Items.Select(item => item.Id), fromBangumi: true, ct);
        var rows = page.Items.Where(item => matches.ContainsKey(item.Id))
            .Select(item => new TransferRow(matches[item.Id], item.Id, item.Title, null))
            .ToArray();
        return new(rows, page.HasNext ? offset + page.Items.Length : null, page.Items.Length - rows.Length);
    }

    private async Task<TransferPage> PushPageAsync(int afterId, CancellationToken ct)
    {
        const int limit = 24;
        var marked = await gateway.QuerySelectionAsync(new(Limit: limit) { AfterTrackingId = afterId }, ct);
        var previousId = afterId;
        foreach (var item in marked)
        {
            if (marked.Count > limit || item.AnimeId <= previousId)
                throw new InvalidDataException("主程序不支持标记分页，请更新验收版。");
            previousId = item.AnimeId;
        }

        var candidates = marked.Where(item => IsTransferable(item.TrackingStatus)).ToArray();
        var matches = await mapping.MatchAsync(candidates.Select(item => item.AnimeId), fromBangumi: false, ct);
        var info = await mapping.InfoAsync(matches.Keys, ct);
        var rows = new List<TransferRow>();
        foreach (var item in candidates)
        {
            if (!matches.TryGetValue(item.AnimeId, out var subject))
                continue;
            var work = info.GetValueOrDefault(item.AnimeId);
            var title = string.IsNullOrWhiteSpace(work?.Title) ? item.Title : work.Title;
            rows.Add(new(item.AnimeId, subject, title, work?.Air));
        }
        // 被过滤的尾项也必须推进游标，否则后续页面会重复读取这些标记。
        return new([.. rows], marked.Count == limit ? previousId : null, marked.Count - rows.Count);
    }

    private static bool IsTransferable(AnimeTrackingStatus? status)
        => status is AnimeTrackingStatus.Watching or AnimeTrackingStatus.PlanToWatch
            or AnimeTrackingStatus.Completed or AnimeTrackingStatus.Following or AnimeTrackingStatus.Dropped;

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

    internal async Task ApplyAsync(bool import, Tokens tokens, string user, TransferPreview preview,
        TransferChoice choice, CancellationToken ct)
    {
        if (!choice.Status && !choice.Score)
            return;

        var row = preview.Row;
        var mapped = await mapping.MatchAsync([row.Id], fromBangumi: false, ct);
        if (mapped.GetValueOrDefault(row.Id) != row.Subject)
            throw new PreviewChangedException();

        var current = await PreviewAsync(tokens, user, row, ct);
        if (current.Local != preview.Local || current.Last != preview.Last
            || current.Remote?.Type != preview.Remote?.Type || current.Remote?.Rate != preview.Remote?.Rate
            || current.Remote?.Private != preview.Remote?.Private)
            throw new PreviewChangedException();

        // 只有写入结果已确认且基线落盘后，才能清除待核对记录。
        var stamp = import
            ? await ImportAsync(current, choice, ct)
            : await PushAsync(tokens, current, choice, ct);
        book.Put(row.Id, AdvanceStamp(current.Last, stamp, choice));
        book.Finish(row.Id);
    }

    private async Task<SyncStamp> ImportAsync(TransferPreview current, TransferChoice choice, CancellationToken ct)
    {
        var remote = current.Remote ?? throw new PreviewChangedException();
        var row = current.Row;
        var local = current.Local;
        var changes = new List<PersonalAnimeChange>(2);
        var summary = new List<string>(2);
        if (choice.Status)
        {
            if (!IsTransferable(choice.ImportAs))
                throw new ArgumentException("请选择本地标记。");
            changes.Add(new(Guid.NewGuid().ToString("N"), PersonalAnimeChangeKind.SetTrackingStatus,
                row.Id, row.Title, "从 Bangumi 导入", TrackingStatus: choice.ImportAs)
            {
                Expected = new(TrackingStatus: current.Local.Status),
            });
            local = local with { Status = choice.ImportAs };
            summary.Add($"本地标记：{TransferRules.LocalLabel(local.Status)}");
        }
        if (choice.Score)
        {
            double? rating = remote.Rate == 0 ? null : remote.Rate;
            changes.Add(new(Guid.NewGuid().ToString("N"), PersonalAnimeChangeKind.SetPersonalRating,
                row.Id, row.Title, "从 Bangumi 导入")
            {
                Rating = rating,
                Expected = new(Rating: current.Local.Rating),
            });
            local = local with { Rating = rating };
            summary.Add($"本地评分：{rating ?? 0}");
        }

        book.Begin(new(row.Id, row.Subject, row.Title, row.Air, "导入", string.Join("；", summary)));
        var result = await gateway.ApplyChangesAsync(new("AniMeido.Plugin.Bangumi", changes), ct);
        if (result.Results.Count == changes.Count && result.Results.All(r => r.PreviewChanged && !r.Applied))
        {
            book.Finish(row.Id);
            throw new PreviewChangedException();
        }
        if (result.Results.Count != changes.Count || result.Results.Any(r => !r.Applied))
            throw new InvalidOperationException("部分变更未确认。");

        // 首次导入记录两端现状，避免立即回推。
        return new(row.Subject, local, remote.Type, remote.Rate,
            ProjectedType: TransferRules.RemoteType(local.Status, row.Air, DateOnly.FromDateTime(DateTime.Today)));
    }

    private async Task<SyncStamp> PushAsync(Tokens tokens, TransferPreview current, TransferChoice choice, CancellationToken ct)
    {
        var row = current.Row;
        var local = current.Local;
        var remote = current.Remote;
        var target = TransferRules.RemoteType(local.Status, row.Air, DateOnly.FromDateTime(DateTime.Today));
        if (target is null)
        {
            if (local.Status != AnimeTrackingStatus.Watching || row.Air.HasValue || choice.PushAs is not (1 or 3))
                throw new ArgumentException();
            target = choice.PushAs.Value;
        }
        if (choice.Status && choice.PushAs != target)
            throw new PreviewChangedException();

        var fields = TransferRules.Push(local, target.Value, current.Last, remote?.Type, remote?.Rate);
        if ((choice.Status && !fields.Status) || (choice.Score && !fields.Score))
            throw new PreviewChangedException();

        var type = choice.Status ? target.Value : remote?.Type ?? throw new ArgumentException("新建远端收藏需要状态。");
        var rate = choice.Score ? TransferRules.Score(local.Rating) : remote?.Rate ?? 0;
        var summary = new List<string>(2);
        if (choice.Status)
            summary.Add($"Bangumi 标记：{AccountClient.CollectionFilters[type]}");
        if (choice.Score)
            summary.Add($"Bangumi 评分：{rate}");
        book.Begin(new(row.Id, row.Subject, row.Title, row.Air, "推送", string.Join("；", summary)));
        await SendOnceAsync(row.Id, () => remote is null
            ? account.CreatePrivateAsync(tokens, row.Subject, type, rate, ct)
            : account.EditAsync(tokens, row.Subject, remote, remote with { Type = type, Rate = rate }, ct));

        // 首次推送只开始跟踪已写入的字段。
        return new(row.Subject, new(choice.Status ? local.Status : null, choice.Score ? local.Rating : null),
            type, rate, choice.Status, choice.Score, choice.Status ? target : null);
    }

    private static SyncStamp AdvanceStamp(SyncStamp? previous, SyncStamp next, TransferChoice choice)
    {
        if (previous is null || (choice.Status && choice.Score))
            return next;

        // 未选字段沿用上次基线。尤其导入列表没有开播日期，不能抹掉之前的「想看」投影。
        if (!choice.Status)
            return next with
            {
                Local = next.Local with { Status = previous.Local.Status },
                RemoteType = previous.RemoteType,
                StatusTracked = previous.StatusTracked,
                ProjectedType = previous.ProjectedType,
            };

        return next with
        {
            Local = next.Local with { Rating = previous.Local.Rating },
            RemoteRate = previous.RemoteRate,
            RatingTracked = previous.RatingTracked,
        };
    }
}
