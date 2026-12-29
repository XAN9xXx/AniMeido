using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTestPages;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopArchiveReviewTargetTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task MoreKeepsTheSubmittedQueryAndOnlyConfirmationMovesTheSelectedRecord(bool confirm)
    {
        var calls = new List<(string, int)>();
        var source = new Source
        {
            KeywordSearch = (query, offset, _) =>
            {
                calls.Add((query, offset));
                List<Anime> items = offset switch
                {
                    0 => [Item(-2), Item(0), Item(1), Item(2), Item(2)],
                    5 => [Item(1), Item(-1)],
                    _ => [Item(2) with { Title = "重复标题" }, Item(3)],
                };
                return Task.FromResult((items, 99, offset == 0 ? 5 : 7));
            },
        };
        return WithIssueAsync("deleted", source, async (page, archive, dialog) =>
        {
            Assert.Equal("选择对应的番剧", dialog.Title);
            var input = Find<TextBox>(dialog, box => box.PlaceholderText == "输入番剧名称");
            var results = Find<ListView>(dialog, _ => true);
            var more = ButtonWithText(dialog, "加载更多");
            Assert.False(dialog.IsPrimaryButtonEnabled || more.IsEnabled);
            input.Text = "  样例  ";
            Invoke(ButtonWithText(dialog, "搜索"));
            Assert.Equal([2], Targets(results));
            Assert.True(more.IsEnabled);
            input.Text = "还没提交的内容";
            Invoke(more);
            Assert.Equal([2], Targets(results));
            Assert.True(more.IsEnabled);
            Invoke(more);
            Assert.Equal([("样例", 0), ("样例", 5), ("样例", 7)], calls);
            Assert.Equal([2, 3], Targets(results));
            Assert.Equal("作品2", ((LocalAnimeTarget)results.Items[0]).Title);
            Assert.False(more.IsEnabled);
            AssertMessage(dialog, "找到 2 部");
            results.SelectedIndex = 1;
            Assert.True(dialog.IsPrimaryButtonEnabled);

            var confirmation = await AcceptChoiceAsync(page, dialog);
            Assert.Equal("把记录移到《作品3》？", confirmation.Title);
            Assert.Equal(ContentDialogButton.Close, confirmation.DefaultButton);
            Assert.NotNull(await archive.GetArchiveAsync(1));
            Assert.Null(await archive.GetArchiveAsync(3));
            Invoke(Find<Button>(confirmation, button => button.Name == (confirm ? "PrimaryButton" : "CloseButton")));
            await page.PendingRead;
            Assert.Equal("来源笔记", (await archive.GetArchiveAsync(confirm ? 3 : 1))?.SummaryNote);
            Assert.Null(await archive.GetArchiveAsync(confirm ? 1 : 3));
            Assert.Equal(confirm ? 0 : 1, ((ItemsControl)page.FindName("PendingReviewList")).Items.Count);
        });
    }

    [Theory]
    [InlineData("conflict")]
    [InlineData("merged_conflict")]
    public Task LocalAndKnownTargetsNeverQueryTheNetworkAndMergeBothNotes(string reason)
    {
        var requests = 0;
        var source = new Source
        {
            KeywordSearch = (_, _, _) =>
            {
                requests++;
                return Task.FromResult((new List<Anime>(), 0, 0));
            },
        };
        return WithIssueAsync(reason, source, async (page, archive, dialog) =>
        {
            if (reason == "conflict")
            {
                Assert.Equal("合并到记录过的作品", dialog.Title);
                var results = Find<ListView>(dialog, _ => true);
                Assert.Equal([2, 3], Targets(results).Order());
                var input = Find<TextBox>(dialog, box => box.PlaceholderText == "输入番剧名称");
                input.Text = "  tArGeT  ";
                Invoke(ButtonWithText(dialog, "搜索"));
                Assert.Equal([2], Targets(results));
                Assert.False(ButtonWithText(dialog, "加载更多").IsEnabled);
                results.SelectedIndex = 0;
                dialog = await AcceptChoiceAsync(page, dialog);
            }

            Assert.Equal("合并到《Target》？", dialog.Title);
            Assert.Equal("合并", dialog.PrimaryButtonText);
            Assert.Equal(ContentDialogButton.Close, dialog.DefaultButton);
            Invoke(Find<Button>(dialog, button => button.Name == "PrimaryButton"));
            await page.PendingRead;
            Assert.Empty(((ItemsControl)page.FindName("PendingReviewList")).Items);
            Assert.Null(await archive.GetArchiveAsync(reason == "conflict" ? -1 : 1));
            var merged = await archive.GetArchiveAsync(2);
            Assert.NotNull(merged);
            Assert.Contains("目标笔记", merged.SummaryNote);
            Assert.Contains("来源笔记", merged.SummaryNote);
            Assert.Equal("保留", (await archive.GetArchiveAsync(3))?.SummaryNote);
            Assert.Equal(0, requests);
        });
    }

    [Fact]
    public async Task FailedLookupCanRetryAndClosingThePickerCancelsOnlyTheInFlightLookup()
    {
        var late = new TaskCompletionSource<(List<Anime>, int, int)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var token = CancellationToken.None;
        var offsets = new List<int>();
        var source = new Source
        {
            KeywordSearch = (query, offset, ct) =>
            {
                offsets.Add(offset);
                if (query == "离线") throw new IOException("合成断网");
                if (query == "空") return Task.FromResult((new List<Anime> { Item(1) }, 1, 1));
                token = ct;
                return late.Task;
            },
        };
        try
        {
            await WithIssueAsync("deleted", source, async (page, archive, dialog) =>
            {
                var input = Find<TextBox>(dialog, box => box.PlaceholderText == "输入番剧名称");
                var search = ButtonWithText(dialog, "搜索");
                input.Text = "离线";
                Invoke(search);
                AssertMessage(dialog, "搜索失败，请稍后重试。");
                Assert.True(search.IsEnabled);
                input.Text = "空";
                Invoke(search);
                AssertMessage(dialog, "没有找到，换个名称试试。");
                input.Text = "未返回";
                Invoke(search);
                Assert.False(search.IsEnabled);
                Assert.Equal([0, 0, 0], offsets);
                Assert.False(token.IsCancellationRequested);
                Invoke(Find<Button>(dialog, b => b.Name == "CloseButton"));
                await page.PendingRead;
                Assert.True(token.IsCancellationRequested);
                var results = Find<ListView>(dialog, _ => true);
                late.SetResult(([Item(4)], 1, 1));
                await Task.Yield();
                Assert.Empty(results.Items);
                Assert.Null(OpenDialog(page));
                Assert.Equal("来源笔记", (await archive.GetArchiveAsync(1))?.SummaryNote);
                Assert.Null(await archive.GetArchiveAsync(4));
            });
        }
        finally { late.TrySetCanceled(); }
    }

    private static Task WithIssueAsync(string reason, Source source, Func<ArchivePage, ArchiveService, ContentDialog, Task> check)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            await archive.UpsertArchiveAsync(reason == "conflict" ? -1 : 1, "来源", null, "来源笔记");
            if (reason != "deleted")
            {
                await archive.UpsertArchiveAsync(2, "Target", 8, "目标笔记");
                await archive.UpsertArchiveAsync(3, "无关作品", null, "保留");
            }
            using (var connection = await fixture.Factory.OpenAsync())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = reason switch
                {
                    "conflict" => "INSERT INTO legacy_anime_refs VALUES(-1,1,'conflict','来源','2026-01-01',NULL)",
                    "merged_conflict" => "INSERT INTO public_id_issues VALUES(1,'merged_conflict',2,'来源','2026-01-01',NULL)",
                    "deleted" => "INSERT INTO public_id_issues VALUES(1,'deleted',NULL,'来源','2026-01-01',NULL)",
                    _ => throw new ArgumentOutOfRangeException(nameof(reason)),
                };
                await command.ExecuteNonQueryAsync();
            }
            var page = fixture.Archives(source);
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                Invoke((Button)page.FindName("PendingReviewBanner"));
                var action = reason switch
                {
                    "conflict" => "选择要合并到的作品…",
                    "merged_conflict" => "合并到《Target》",
                    _ => "选择对应的番剧…",
                };
                Button? primary = null;
                await WaitForAsync(() => (primary = Descendants(page).OfType<Button>().SingleOrDefault(
                    b => b.Tag is PendingReviewItem && Equals(b.Content, action))) is { IsLoaded: true });
                Assert.Contains(Descendants(page).OfType<TextBlock>(), text => text.Text == "你的记录：档案");
                Invoke(primary!);
                await check(page, archive, await WaitForDialogAsync(page));
            }
            finally
            {
                await DetachAsync(root, page);
                await page.PendingRead;
                await page.PendingOperation;
            }
        });

    private static int[] Targets(ListView list)
        => list.Items.Cast<LocalAnimeTarget>().Select(item => item.AnimeId).ToArray();

    private static Button ButtonWithText(ContentDialog dialog, string label)
        => Find<Button>(dialog, button => Equals(button.Content, label));

    private static void AssertMessage(ContentDialog dialog, string message)
        => Assert.Contains(Descendants(dialog).OfType<TextBlock>(), text => text.Text == message);

    private static async Task<ContentDialog> AcceptChoiceAsync(ArchivePage page, ContentDialog picker)
    {
        Invoke(Find<Button>(picker, button => button.Name == "PrimaryButton"));
        await WaitForAsync(() => OpenDialog(page) is { IsLoaded: true } next && !ReferenceEquals(picker, next));
        return OpenDialog(page)!;
    }
}
