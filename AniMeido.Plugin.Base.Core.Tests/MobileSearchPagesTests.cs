using AniMeido.Contracts.Models;
using AniMeido.Mobile;

namespace AniMeido.Tests;

public sealed class MobileSearchPagesTests
{
    [Fact]
    public async Task BlockedPageKeepsTheServerCursorAndRedisplaysWithoutRequestingItAgain()
    {
        var source = new Source();
        var first = Work(1);
        source.Page([first], total: 8, nextOffset: 5);
        source.Page([Work(1), Work(2)], total: 8, nextOffset: 8);
        var search = new MobileSearchPages("  作品 ");
        var marks = new Dictionary<int, AnimeTrackingStatus> { [1] = AnimeTrackingStatus.Blocked };

        await search.LoadAsync(source, more: false, default);
        Assert.Empty(search.Visible(marks));
        Assert.True(search.HasMore);
        await search.LoadAsync(source, more: true, default);
        Assert.Equal(2, Assert.Single(search.Visible(marks)).ID);
        Assert.False(search.HasMore);

        marks.Clear();
        await search.LoadAsync(source, more: false, default);
        var visible = search.Visible(marks);
        Assert.Equal([1, 2], visible.Select(work => work.ID));
        Assert.Same(first, visible[0]);
        Assert.Equal([("作品", 0), ("作品", 5)], source.Requests);
    }

    [Fact]
    public async Task PageNotificationsRemoveTheOldFooterBeforeInsertingOnlyNewVisibleRows()
    {
        var source = new Source();
        var first = Work(1);
        source.Page([first, Work(2)], total: 9, nextOffset: 2);
        source.Page([Work(3), Work(1)], total: 9, nextOffset: 4);
        source.Page([Work(4), Work(5)], total: 9, nextOffset: 7);
        source.Page([Work(5)], total: 9, nextOffset: 9);
        var search = new MobileSearchPages("甲");
        var marks = new Dictionary<int, AnimeTrackingStatus>
        {
            [2] = AnimeTrackingStatus.Blocked,
            [3] = AnimeTrackingStatus.Blocked,
        };
        var rows = new PosterRows();
        var updates = new Updates(rows);

        async Task Next(bool append)
        {
            updates.Log.Clear();
            await search.LoadAsync(source, append, default);
            rows.Display(search.Visible(marks), search.HasMore, append, updates);
            Assert.Same(first, rows[0]);
        }

        await Next(false);
        Assert.Equal([("reset", 0, 0, 2)], updates.Log);
        Assert.Equal(1, rows.FooterIndex);

        await Next(true);
        Assert.Equal([("remove", 1, 1, 1), ("insert", 1, 1, 2)], updates.Log);
        Assert.Equal(1, rows.FooterIndex);

        await Next(true);
        Assert.Equal([("remove", 1, 1, 1), ("insert", 1, 2, 3), ("insert", 3, 1, 4)], updates.Log);
        Assert.Equal([1, 4, 5], new[] { rows[0].ID, rows[1].ID, rows[2].ID });
        Assert.Equal(3, rows.FooterIndex);

        await Next(true);
        Assert.Equal([("remove", 3, 1, 3)], updates.Log);
        Assert.Null(rows.FooterIndex);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task VisibilityChangesDuringTheNextPageReplaceStaleRowsAndMoveTheFooter(
        bool revealFirst, bool blockNext)
    {
        var source = new Source();
        source.Page([Work(1), Work(2)], total: 4, nextOffset: 2);
        var reply = new TaskCompletionSource<(List<Anime>, int, int)>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Pages.Enqueue(reply.Task);
        var search = new MobileSearchPages("甲");
        var marks = new Dictionary<int, AnimeTrackingStatus>();
        if (revealFirst) marks[1] = AnimeTrackingStatus.Blocked;
        var rows = new PosterRows();
        var updates = new Updates(rows);
        await search.LoadAsync(source, false, default);
        rows.Display(search.Visible(marks), search.HasMore, false, updates);
        updates.Log.Clear();

        var next = search.LoadAsync(source, true, default);
        if (revealFirst) marks.Clear();
        else marks[1] = AnimeTrackingStatus.Blocked;
        if (blockNext) marks[3] = AnimeTrackingStatus.Blocked;
        reply.SetResult(([Work(3)], 4, blockNext ? 3 : 4));
        await next;
        rows.Display(search.Visible(marks), search.HasMore, true, updates);

        int[] expected = revealFirst ? [1, 2, 3] : blockNext ? [2] : [2, 3];
        Assert.Equal(expected, Enumerable.Range(0, rows.FooterIndex ?? rows.ItemCount).Select(i => rows[i].ID));
        Assert.Equal(blockNext ? expected.Length : (int?)null, rows.FooterIndex);
        Assert.Equal([("reset", 0, 0, expected.Length + (blockNext ? 1 : 0))], updates.Log);
    }

    [Fact]
    public void EmptyFirstPageCanLoadMoreAndReplacingTheListDropsAnyOldFooterAndRows()
    {
        var rows = new PosterRows();
        var updates = new Updates(rows);
        var page = new PosterItems();
        rows.Display(page, true, false, updates);
        Assert.Equal(0, rows.FooterIndex);
        Assert.Equal(1, rows.ItemCount);

        page.Append([Work(1)]);
        updates.Log.Clear();
        rows.Display(page, true, true, updates);
        Assert.Equal([("remove", 0, 1, 0), ("insert", 0, 1, 1), ("insert", 1, 1, 2)], updates.Log);

        page.Clear();
        page.Append([Work(2), Work(3)]);
        updates.Log.Clear();
        rows.Display(page, false, false, updates);
        Assert.Null(rows.FooterIndex);
        Assert.Equal(2, rows[0].ID);
        rows.RefreshMark(1, updates);
        rows.RefreshMark(2, updates);
        var refreshed = Work(3) with { Title = "补全标题" };
        rows.UpdateShelfRows(new Dictionary<int, Anime> { [1] = Work(1), [3] = refreshed }, updates);
        Assert.Equal([("reset", 0, 0, 2), ("change", 0, 1, 2), ("change", 1, 1, 2)], updates.Log);
        Assert.Same(refreshed, rows[1]);
        Assert.NotSame(refreshed, page[1]);
    }

    // RecyclerView 在接收每条通知时就能读取新的行数。
    private sealed class Updates(PosterRows rows) : IPosterUpdates
    {
        internal List<(string Change, int Start, int Count, int Total)> Log { get; } = [];
        public void NotifyDataSetChanged() => Log.Add(("reset", 0, 0, rows.ItemCount));
        public void NotifyItemRemoved(int position) => Log.Add(("remove", position, 1, rows.ItemCount));
        public void NotifyItemInserted(int position) => NotifyItemRangeInserted(position, 1);
        public void NotifyItemRangeInserted(int start, int count) => Log.Add(("insert", start, count, rows.ItemCount));
        public void NotifyItemChanged(int position) => Log.Add(("change", position, 1, rows.ItemCount));
    }

    [Fact]
    public async Task FailedAppendKeepsTheSuccessfulPageAndRetriesFromTheSameOffset()
    {
        var source = new Source();
        source.Page([Work(1)], total: 2, nextOffset: 1);
        source.Pages.Enqueue(Task.FromException<(List<Anime>, int, int)>(new IOException("离线")));
        source.Page([Work(2)], total: 2, nextOffset: 2);
        var search = new MobileSearchPages("甲");
        var marks = new Dictionary<int, AnimeTrackingStatus>();

        await search.LoadAsync(source, more: false, default);
        await Assert.ThrowsAsync<IOException>(() => search.LoadAsync(source, more: true, default));
        Assert.Equal(1, Assert.Single(search.Visible(marks)).ID);
        Assert.True(search.HasMore);
        await search.LoadAsync(source, more: true, default);
        Assert.Equal([1, 2], search.Visible(marks).Select(work => work.ID));
        Assert.Equal([("甲", 0), ("甲", 1), ("甲", 1)], source.Requests);
    }

    [Fact]
    public async Task LateReplyFromACancelledRequestCannotChangeTheResultsOrTheCursor()
    {
        var source = new Source();
        var reply = new TaskCompletionSource<(List<Anime>, int, int)>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Pages.Enqueue(reply.Task);
        source.Page([Work(2)], total: 1, nextOffset: 1);
        var search = new MobileSearchPages("甲");
        using var cancelled = new CancellationTokenSource();

        var pending = search.LoadAsync(source, more: false, cancelled.Token);
        cancelled.Cancel();
        await search.LoadAsync(source, more: false, default);
        reply.SetResult(([Work(1)], 10, 3));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.False(search.HasMore);
        Assert.Equal(2, Assert.Single(search.Visible(new Dictionary<int, AnimeTrackingStatus>())).ID);
    }

    [Fact]
    public async Task EmptyQueryDoesNotStartAPage()
    {
        var source = new Source();
        var search = new MobileSearchPages("   ");
        await search.LoadAsync(source, more: false, default);
        Assert.Empty(source.Requests);
        Assert.False(search.HasMore);
        Assert.Empty(search.Keyword);
    }

    private static Anime Work(int id) => new(id, $"作品 {id}", null, [], null, null, "", 2026, 10, null);

    private sealed class Source : StrictAnimeDataSource
    {
        internal List<(string Query, int Offset)> Requests { get; } = [];
        internal Queue<Task<(List<Anime>, int, int)>> Pages { get; } = new();

        internal void Page(List<Anime> works, int total, int nextOffset)
            => Pages.Enqueue(Task.FromResult((works, total, nextOffset)));

        public override Task<(List<Anime> Results, int Total, int NextOffset)> SearchByKeywordAsync(
            string keyword, int offset, CancellationToken ct)
        {
            Requests.Add((keyword, offset));
            return Pages.Dequeue();
        }
    }
}
