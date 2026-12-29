using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Plugin.Base.ViewModels;

public sealed class PendingReviewViewModel(PendingReviewService pending, PersonalIdRemapService remap)
{
    private int _loadGeneration;
    internal IReadOnlyList<PendingReviewRow> Pending { get; private set; } = [];
    internal IReadOnlyList<PendingReviewRow> Kept { get; private set; } = [];

    public async Task LoadAsync(CancellationToken ct = default)
    {
        var generation = Interlocked.Increment(ref _loadGeneration);
        var items = await pending.GetItemsAsync(ct).ConfigureAwait(false);
        if (generation != _loadGeneration || ct.IsCancellationRequested) return;
        Pending = items.Where(i => i.KeptAt is null).Select(i => new PendingReviewRow(i)).ToList();
        Kept = items.Where(i => i.KeptAt is not null).Select(i => new PendingReviewRow(i)).ToList();
    }

    public async Task<IReadOnlyList<LocalAnimeTarget>> GetTargetsAsync(int from, CancellationToken ct) =>
        (await pending.GetLocalTargetsAsync(ct).ConfigureAwait(false)).Where(t => t.AnimeId != from).ToList();

    public Task SetKeptAsync(PendingReviewItem item, bool kept, CancellationToken ct) => pending.SetKeptAsync(item.AnimeId, kept, ct);

    internal async Task<PendingRebind> PrepareAsync(PendingReviewItem item, LocalAnimeTarget target, CancellationToken ct)
    {
        var local = await GetTargetsAsync(item.AnimeId, ct).ConfigureAwait(false);
        return new(item, target, local.Any(a => a.AnimeId == target.AnimeId));
    }

    // 确认的是这一份提案。等待期间目标新增了记录时，由写入事务拒绝未确认的合并。
    internal Task ApplyAsync(PendingRebind proposal, CancellationToken ct)
        => remap.RebindAsync(proposal.Source.AnimeId, proposal.Target.AnimeId, proposal.Merges, ct);
}

internal sealed record PendingRebind(PendingReviewItem Source, LocalAnimeTarget Target, bool Merges)
{
    internal string Title => Merges ? $"合并到《{Target.Title}》？" : $"把记录移到《{Target.Title}》？";
    internal string Message => Merges
        ? "观看记录、截图、感想和标签都会保留。笔记会接在一起。追番状态和计划保留最近更新的一份，观看进度按集合并。"
        : $"《{Source.Title}》的记录将移到《{Target.Title}》下。";
    internal string Action => Merges ? "合并" : "移过去";
}
