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
public sealed class DesktopScreenshotEditorTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ScreenshotSettingsOnlyPublishAnAcceptedValidEdit(bool cancel)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            var original = Settings(fixture) with { Enabled = true };
            await archive.SaveScreenshotSettingsAsync(original);
            var page = fixture.Archives(new Source());
            try
            {
                await AttachArchiveAsync(root, page);
                OpenScreenshotSettings(page);
                var dialog = await WaitForDialogAsync(page);
                Find<ToggleSwitch>(dialog, toggle => Equals(toggle.Header, "F12 全局截图")).IsOn = false;
                var directory = Find<TextBox>(dialog, box => Equals(box.Header, "新截图保存目录"));
                directory.Text = " ";
                var save = Find<Button>(dialog, "PrimaryButton");
                Invoke(save);
                await page.PendingOperation;
                Assert.Same(dialog, OpenDialog(root));
                Assert.True(dialog.IsPrimaryButtonEnabled);
                Assert.True(fixture.ScreenshotShortcut!.IsEnabled);
                Assert.Equal(original, await archive.GetScreenshotSettingsAsync());

                OpenScreenshotSettings(page);
                Assert.Same(dialog, OpenDialog(root));
                var path = Path.Combine(original.RootDirectory, "other");
                directory.Text = path;
                Invoke(cancel ? Find<Button>(dialog, "CloseButton") : save);
                await page.PendingRead;
                await page.PendingOperation;
                Assert.Null(OpenDialog(root));
                Assert.Equal(cancel ? original : original with { Enabled = false, RootDirectory = path },
                    await archive.GetScreenshotSettingsAsync());
                Assert.Equal(cancel, fixture.ScreenshotShortcut.IsEnabled);
            }
            finally { await LeaveAsync(root, page); }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "Mechanism")]
    public Task ScreenshotEditorsShareAdmissionAcrossSlowReads(bool settingsFirst)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var page = fixture.Archives(new Source());
            await SeedShotAsync(fixture);
            await page.OnNavigatedToAsync("audit-shot");
            var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var late = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = new List<string>();
            async Task<T> ReadAsync<T>(string name, T result)
            {
                calls.Add(name);
                await (calls.Count == 1 ? read : late).Task;
                return result;
            }

            page.ReadScreenshotTargetsAsync = _ => ReadAsync<IReadOnlyList<LocalAnimeTarget>>("编辑截图", []);
            page.ReadScreenshotSettingsAsync = _ => ReadAsync("截图设置", Settings(fixture));
            try
            {
                await AttachArchiveAsync(root, page);
                Action<ArchivePage> first = settingsFirst ? OpenScreenshotSettings : EditScreenshot;
                Action<ArchivePage> second = settingsFirst ? EditScreenshot : OpenScreenshotSettings;
                var expected = settingsFirst ? "截图设置" : "编辑截图";
                first(page);
                first(page);
                second(page);
                Assert.Equal(expected, Assert.Single(calls));

                read.SetResult();
                var dialog = await WaitForDialogAsync(page);
                Assert.Equal(expected, dialog.Title);
                dialog.Hide();
                late.SetResult();
                await page.PendingRead.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Null(OpenDialog(root));
                Assert.Single(calls);

                first(page);
                Assert.Equal(expected, (await WaitForDialogAsync(page)).Title);
                Assert.Equal(2, calls.Count);
            }
            finally
            {
                read.TrySetResult();
                late.TrySetResult();
                await LeaveAsync(root, page);
            }
        });

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [Trait("Category", "Mechanism")]
    public Task EditorCanReopenAfterAnInterruptedRead(bool settings, bool fail)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            await SeedShotAsync(fixture);
            var page = fixture.Archives(new Source());
            await page.OnNavigatedToAsync("audit-shot");
            var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            async Task<T> PauseFirstAsync<T>(T result)
            {
                if (++calls == 1) await read.Task;
                return result;
            }

            page.ReadScreenshotSettingsAsync = _ => PauseFirstAsync(Settings(fixture));
            page.ReadScreenshotTargetsAsync = _ => PauseFirstAsync<IReadOnlyList<LocalAnimeTarget>>([]);
            Action<ArchivePage> open = settings ? OpenScreenshotSettings : EditScreenshot;
            try
            {
                await AttachArchiveAsync(root, page);
                open(page);
                Assert.Equal(1, calls);
                if (fail) read.SetException(new IOException("合成读取失败"));
                else
                {
                    await DetachAsync(root, page);
                    read.SetResult();
                }
                await page.PendingRead;
                Assert.Null(OpenDialog(root));

                if (!fail) await AttachArchiveAsync(root, page);
                open(page);
                Assert.Equal(settings ? "截图设置" : "编辑截图", (await WaitForDialogAsync(page)).Title);
                Assert.Equal(2, calls);
            }
            finally
            {
                read.TrySetResult();
                await LeaveAsync(root, page);
            }
        });

    [Theory]
    [InlineData(null, false, null)]
    [InlineData(11, false, 11)]
    [InlineData(null, true, 22)]
    [InlineData(11, true, 11)]
    public Task ScreenshotTargetSearchKeepsExplicitChoiceAndNeverSelectsAnUnrelatedWork(
        int? currentId, bool hasMatch, int? expectedId)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            await SeedShotAsync(fixture);
            if (currentId.HasValue)
                await archive.UpdateScreenshotMetadataAsync("audit-shot", currentId, "原作品", null, "原备注");
            var searched = false;
            var page = fixture.Archives(new Source
            {
                KeywordSearch = (query, _, _) =>
                {
                    Assert.Equal("搜索词", query);
                    searched = true;
                    List<Anime> results = hasMatch ? [Item(22)] : [];
                    return Task.FromResult((results, results.Count, results.Count));
                },
            });
            page.ReadScreenshotTargetsAsync = _ => Task.FromResult<IReadOnlyList<LocalAnimeTarget>>([new(11, "原作品")]);
            await page.OnNavigatedToAsync("audit-shot");
            try
            {
                await AttachArchiveAsync(root, page);
                EditScreenshot(page);
                var dialog = await WaitForDialogAsync(page);
                var fields = Assert.IsType<StackPanel>(dialog.Content).Children;
                fields.OfType<TextBox>().Single(box => box.PlaceholderText == "输入名称搜索其他作品").Text = "搜索词";
                var search = fields.OfType<Button>().Single(button => button.Content as string == "搜索作品");
                Invoke(search);
                await WaitForLoadAsync(() => searched && search.IsEnabled);
                var noMatchNotice = fields.OfType<TextBlock>().Any(text =>
                    text.Visibility == Visibility.Visible && text.Text.Contains("没有找到", StringComparison.Ordinal));
                fields.OfType<TextBox>().Single(box => box.Header as string == "截图备注").Text = "新备注";
                Invoke(Find<Button>(dialog, "PrimaryButton"));
                await WaitForLoadAsync(() => OpenDialog(root) is null);
                await page.PendingRead;
                var saved = Assert.Single(await archive.GetScreenshotsAsync());
                Assert.Equal("新备注", saved.ContextNote);
                Assert.Equal(expectedId, saved.AnimeId);
                Assert.Equal(!hasMatch, noMatchNotice);
            }
            finally
            {
                OpenDialog(root)?.Hide();
                await LeaveAsync(root, page);
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "Mechanism")]
    public Task ClosingTheEditorHoldsBothActionsUntilTheAcceptedSaveFinishes(bool settings)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            await SeedShotAsync(fixture);
            var page = fixture.Archives(new Source());
            await page.OnNavigatedToAsync("audit-shot");
            var reads = 0;
            page.ReadScreenshotTargetsAsync = _ => { reads++; return Task.FromResult<IReadOnlyList<LocalAnimeTarget>>([]); };
            page.ReadScreenshotSettingsAsync = _ => { reads++; return Task.FromResult(Settings(fixture)); };
            try
            {
                await AttachArchiveAsync(root, page);
                Action<ArchivePage> open = settings ? OpenScreenshotSettings : EditScreenshot;
                open(page);
                var dialog = await WaitForDialogAsync(page);
                if (!settings)
                {
                    Find<TextBox>(dialog, box => Equals(box.Header, "截图备注")).Text = "新备注";
                    var episode = Find<NumberBox>(dialog, _ => true);
                    Assert.Equal(Visibility.Visible, episode.Visibility);
                    episode.Value = 3;
                }

                using (await LockDatabaseAsync(fixture))
                {
                    Invoke(Find<Button>(dialog, "PrimaryButton"));
                    await WaitForLoadAsync(() => !page.PendingOperation.IsCompleted);
                    dialog.Hide();
                    await WaitForLoadAsync(() => OpenDialog(root) is null);
                    EditScreenshot(page);
                    OpenScreenshotSettings(page);
                    Assert.Equal(1, reads);
                }
                await page.PendingOperation;
                await page.PendingRead;
                var archive = new ArchiveService(fixture.Factory);
                if (settings) Assert.Equal(Settings(fixture), await archive.GetScreenshotSettingsAsync());
                else
                {
                    var saved = Assert.Single(await archive.GetScreenshotsAsync());
                    Assert.Equal("新备注", saved.ContextNote);
                    Assert.Equal(3, saved.EpisodeNumber);
                }
                open(page);
                await WaitForDialogAsync(page);
                Assert.Equal(2, reads);
            }
            finally { await LeaveAsync(root, page); }
        });

    [Fact]
    public Task LeavingDiscardsUnconfirmedTagsAndTheNextVisitCanAddAndRemoveThem()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            await SeedShotAsync(fixture);
            var archive = new ArchiveService(fixture.Factory);
            var page = fixture.Archives(new Source());
            await page.OnNavigatedToAsync("audit-shot");
            try
            {
                await AttachArchiveAsync(root, page);
                var unfinished = await EditTagsAsync("未确认");
                Assert.False(page.TryRefreshFromKeyboard(_ => Assert.Fail("编辑时不应刷新")));
                OpenScreenshotSettings(page);
                Assert.Same(unfinished, OpenDialog(root));
                await LeaveAsync(root, page);
                await WaitForAsync(() => !unfinished.IsLoaded);
                Assert.Empty(await archive.GetScreenshotTagsAsync("audit-shot"));

                await AttachArchiveAsync(root, page);
                var dialog = await EditTagsAsync("海边，教室, 海边");
                await SaveTagsAsync(page, dialog);
                Assert.Equal(new[] { "教室", "海边" }, (await archive.GetScreenshotTagsAsync("audit-shot")).Order(StringComparer.Ordinal));
                var tags = (ItemsControl)page.FindName("ScreenshotDetailTags");
                await WaitForAsync(() => Descendants(tags).OfType<Button>().Any(button => Equals(button.DataContext, "海边")));
                Invoke(Find<Button>(tags, button => Equals(button.DataContext, "海边")));
                await page.PendingOperation;
                Assert.Equal("教室", Assert.Single(await archive.GetScreenshotTagsAsync("audit-shot")));
                Assert.Equal("教室", Assert.Single(tags.Items.Cast<string>()));
            }
            finally { await LeaveAsync(root, page); }

            async Task<ContentDialog> EditTagsAsync(string text)
            {
                Invoke(Find<Button>(page, button => Equals(button.Content, "＋ 添加标签")));
                var dialog = await WaitForDialogAsync(page);
                Assert.Equal("添加截图标签", dialog.Title);
                Assert.IsType<TextBox>(dialog.Content).Text = text;
                return dialog;
            }
        });

    [Fact]
    public Task BatchLabelsGoOnlyToTheSelectedScreenshots()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            foreach (var id in new[] { "first", "second", "third" }) await SeedShotAsync(fixture, id);
            var page = fixture.Archives(new Source());
            await page.OnNavigatedToAsync("first");
            try
            {
                await AttachArchiveAsync(root, page);
                Invoke((Button)page.FindName("ScreenshotBatchButton"));
                var grid = (GridView)page.FindName("ScreenshotList");
                var groups = (Microsoft.UI.Xaml.Data.CollectionViewSource)page.Resources["ScreenshotGroupsSource"];
                grid.SelectedItems.Clear();
                foreach (var item in ((ScreenshotDayGroup[])groups.Source).SelectMany(day => day).Where(s => s.ScreenshotId != "first"))
                    grid.SelectedItems.Add(item);
                Assert.Equal(2, grid.SelectedItems.Count);
                Invoke((Button)page.FindName("ScreenshotBatchTagButton"));
                var dialog = await WaitForDialogAsync(page);
                Assert.Equal("批量添加标签", dialog.Title);
                Assert.IsType<TextBox>(dialog.Content).Text = "夜景";
                await SaveTagsAsync(page, dialog);

                var archive = new ArchiveService(fixture.Factory);
                Assert.Empty(await archive.GetScreenshotTagsAsync("first"));
                Assert.Equal("夜景", Assert.Single(await archive.GetScreenshotTagsAsync("second")));
                Assert.Equal("夜景", Assert.Single(await archive.GetScreenshotTagsAsync("third")));
            }
            finally { await LeaveAsync(root, page); }
        });

    private static async Task SaveTagsAsync(ArchivePage page, ContentDialog dialog)
    {
        Invoke(Find<Button>(dialog, "PrimaryButton"));
        await WaitForLoadAsync(() => !dialog.IsLoaded);
        await page.PendingOperation;
        await page.PendingRead;
    }

    private static Task SeedShotAsync(Fixture fixture, string id = "audit-shot")
        => new ArchiveService(fixture.Factory).InsertScreenshotAsync(new(id,
            Path.Combine(Path.GetDirectoryName(fixture.DatabasePath)!, id + ".png"),
            "fixture", DateTimeOffset.Now, "合成窗口", "fixture", 640, 480, null, null, null, null, "原备注", false));

    private static ScreenshotSettings Settings(Fixture fixture)
        => new(false, Path.Combine(Path.GetDirectoryName(fixture.DatabasePath)!, "shots"), false, false);

    private static void OpenScreenshotSettings(ArchivePage page) => InvokeScreenshotMenu(page, "截图设置");

    private static void EditScreenshot(ArchivePage page)
        => Invoke(Find<Button>(page, button => button.Content as string == "编辑信息"));

    private static async Task LeaveAsync(Grid root, ArchivePage page)
    {
        await DetachAsync(root, page);
        await page.PendingOperation;
        await page.PendingRead;
    }
}
