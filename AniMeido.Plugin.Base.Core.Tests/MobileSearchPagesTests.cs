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
