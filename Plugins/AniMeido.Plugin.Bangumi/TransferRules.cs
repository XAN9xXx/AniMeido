using AniMeido.Contracts.Models;
using System.Collections.Immutable;
using System.Text.Json;

namespace AniMeido.Plugin.Bangumi;

internal sealed record LocalMark(AnimeTrackingStatus? Status,double? Rating);
internal sealed record SyncStamp(int Subject,LocalMark Local,int RemoteType,int RemoteRate,bool StatusTracked=true,bool RatingTracked=true,int? ProjectedType=null);
internal sealed record PushFields(bool Status,bool Score,bool Conflict);

internal sealed record ImportPlan(LocalMark Local, RemoteMark Remote)
{
    internal AnimeTrackingStatus? SuggestedStatus => Remote.Type switch
    {
        2 => AnimeTrackingStatus.Completed,
        5 => AnimeTrackingStatus.Dropped,
        _ => null,
    };

    internal bool SelectStatus => Local.Status is null && SuggestedStatus.HasValue;
    internal bool CanSetScore => (Local.Rating ?? 0) != Remote.Rate;
    internal bool SelectScore => CanSetScore && Local.Rating is null;

    internal static bool CanConfirm(bool status, bool score, AnimeTrackingStatus? mapping)
        => (status || score) && (!status || TransferRules.IsTransferable(mapping));
}

/// <summary>预览和实际推送分别用当时的日期计算；跨过开播日后不能沿用旧的目标标记。</summary>
internal sealed record PushPlan(int? Target, int Rate, bool NeedsMapping, PushFields Fields, RemoteMark? Remote)
{
    internal static ImmutableArray<int> WatchingTargets { get; } = [1, 3];

    internal static PushPlan For(TransferPreview preview, DateOnly today, int? mapping = null)
    {
        var local = preview.Local;
        var remote = preview.Remote;
        var target = TransferRules.RemoteType(local.Status, preview.Row.Air, today);
        var needsMapping = local.Status == AnimeTrackingStatus.Watching && preview.Row.Air is null;
        if (needsMapping && mapping is { } chosen && WatchingTargets.Contains(chosen))
            target = mapping;

        var fields = TransferRules.Push(local, target ?? 0, preview.Last, remote?.Type, remote?.Rate);
        return new(target, TransferRules.Score(local.Rating), needsMapping, fields, remote);
    }

    internal bool CanSetStatus => Target.HasValue && Fields.Status;
    internal bool CanSetScore => Target.HasValue && Fields.Score;

    private bool IncludesOnlyAvailableFields(bool status, bool score)
        => (!status || CanSetStatus) && (!score || CanSetScore);

    internal bool CanConfirm(bool status, bool score)
        => (status || score) && (status || Remote is not null) && IncludesOnlyAvailableFields(status, score);

    internal (int Type, int Rate) Resolve(TransferChoice choice)
    {
        if (Target is not { } target)
            throw new ArgumentException();
        if ((choice.Status && choice.PushAs != target) || !IncludesOnlyAvailableFields(choice.Status, choice.Score))
            throw new PreviewChangedException();

        var type = choice.Status ? target : Remote?.Type ?? throw new ArgumentException("新建远端收藏需要状态。");
        var rate = choice.Score ? Rate : Remote?.Rate ?? 0;
        return (type, rate);
    }
}

internal static class TransferRules
{
    internal static ImmutableArray<AnimeTrackingStatus> LocalStates { get; } =
    [
        AnimeTrackingStatus.Following, AnimeTrackingStatus.Watching, AnimeTrackingStatus.PlanToWatch,
        AnimeTrackingStatus.Completed, AnimeTrackingStatus.Dropped,
    ];

    internal static bool IsTransferable(AnimeTrackingStatus? status)
        => status is { } value && LocalStates.Contains(value);

    internal static string LocalLabel(AnimeTrackingStatus? s)=>s switch
    {
        AnimeTrackingStatus.Following=>"关注",AnimeTrackingStatus.Watching=>"追番中",AnimeTrackingStatus.PlanToWatch=>"补番中",
        AnimeTrackingStatus.Completed=>"已看完",AnimeTrackingStatus.Dropped=>"弃坑",AnimeTrackingStatus.Blocked=>"已屏蔽",
        AnimeTrackingStatus.NotInterested=>"不感兴趣",_=>"未标记"
    };
    internal static int? RemoteType(AnimeTrackingStatus? status,DateOnly? air,DateOnly today)=>status switch
    {
        AnimeTrackingStatus.Watching when air.HasValue => air.Value>today ? 1 : 3,
        AnimeTrackingStatus.PlanToWatch=>3, AnimeTrackingStatus.Following=>1,
        AnimeTrackingStatus.Completed=>2, AnimeTrackingStatus.Dropped=>5,_=>null
    };
    internal static int Score(double? rating)=>rating is null ? 0 : Math.Clamp((int)Math.Round(rating.Value,MidpointRounding.AwayFromZero),1,10);
    internal static PushFields Push(LocalMark local,int target,SyncStamp? last,int? remoteType,int? remoteRate)
    {
        bool status=target!=remoteType && (last==null || !last.StatusTracked || local.Status!=last.Local.Status ||
            // 同一追番状态也可能从未开播进入放送期。只在上次确实对应想看时转换。
            (local.Status==AnimeTrackingStatus.Watching && last.ProjectedType==1 && target==3));
        bool score=Score(local.Rating)!=(remoteRate??0) && (last==null || !last.RatingTracked ? local.Rating.HasValue : local.Rating!=last.Local.Rating);
        bool conflict=last!=null && ((status && last.StatusTracked && last.RemoteType!=remoteType)||(score && last.RatingTracked && last.RemoteRate!=remoteRate));
        return new(status,score,conflict);
    }
}
internal sealed record PendingTransfer(int Id,int Subject,string Title,DateOnly? Air,string Action,string Expected,int Offset=0);
internal sealed class SyncBook
{
    private readonly string _path;
    private readonly Dictionary<int,SyncStamp> _items;
    internal SyncBook(string dir,long account)
    {
        if(account<=0)throw new InvalidDataException("账号 ID 无效。");
        _path=Path.Combine(dir,$"sync-{account}.json");
        _items=File.Exists(_path)?JsonSerializer.Deserialize<Dictionary<int,SyncStamp>>(File.ReadAllBytes(_path))??throw new InvalidDataException():[];
    }
    private string PendingPath=>Path.ChangeExtension(_path,"pending.json");
    internal PendingTransfer[] Pending=>File.Exists(PendingPath)
        ? JsonSerializer.Deserialize<PendingTransfer[]>(File.ReadAllBytes(PendingPath))??throw new InvalidDataException() : [];
    internal void Begin(PendingTransfer pending)
    {
        var entries=Pending;
        if(entries.Any(x=>x.Id==pending.Id))throw new InvalidOperationException("请先核对上次的写入结果。");
        Save(PendingPath,entries.Append(pending).ToArray());
    }
    internal void Finish(int id)=>Save(PendingPath,Pending.Where(x=>x.Id!=id).ToArray());
    private static void Save<T>(string path,T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllBytes(tmp,JsonSerializer.SerializeToUtf8Bytes(value));File.Move(tmp,path,true);}
        finally{File.Delete(tmp);}
    }
    internal SyncStamp? Find(int id,int bgm)=>_items.TryGetValue(id,out var v)&&v.Subject==bgm?v:null;
    internal void Put(int id,SyncStamp value)
    {
        var updated=new Dictionary<int,SyncStamp>(_items){[id]=value};
        Save(_path,updated);
        _items[id]=value;
    }
}
