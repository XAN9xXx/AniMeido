using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.App.Services;
using AniMeido.Plugin.Base.Views;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Reflection;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopDataDragPageTests
{
    [Theory]
    [MemberData(nameof(DesktopInteractionRenderTests.Modes), MemberType = typeof(DesktopInteractionRenderTests))]
    public Task DataActionsAndDropZoneActionsUseTheActiveSettingRow(DesktopVisualStyle visual, bool dark)
        => DesktopInteractionRenderTests.WithThemeAsync(visual, dark, async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var data = fixture.DataSettings();
            var zones = new DragZoneSettingsPage(new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragZoneSettingsPage>.Instance);
            foreach (var page in new Page[] { data, zones })
            {
                try
                {
                    await AttachAsync(root, page);
                    await (page == data ? data.PendingActivation : zones.PendingActivation);
                    root.UpdateLayout();
                    var resources = Application.Current.Resources;
                    var rows = UnoVisualEvidence.Descendants(page).OfType<Border>()
                        .Where(row => row.Style == resources["DesktopSettingRowStyle"]).ToArray();
                    Assert.Equal(page == data ? 8 : ((ItemsControl)zones.FindName("ZoneConfigList")).Items.Count, rows.Length);
                    Assert.NotEmpty(rows);
                    foreach (var row in rows)
                    {
                        Assert.Equal((Thickness)resources["DesktopSettingRowBorderThickness"], row.BorderThickness);
                        Assert.Contains(UnoVisualEvidence.Descendants(row), item => item is Button);
                    }
                    await UnoVisualEvidence.CaptureAsync(page, "settings-rows", $"{page.GetType().Name}-{visual}-{dark}");
                }
                finally { await DetachAsync(root, page); }
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ManualBackupCommitsOnceEvenIfItsSuccessNotificationCannotBeShown(bool rejectNotification)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var page = fixture.DataSettings();
            var messages = new List<(string Text, bool Error)>();
            void Notify(string text, bool error)
            {
                messages.Add((text, error));
                if (rejectNotification && !error) throw new InvalidOperationException("测试通知窗口已关闭");
            }

            await AttachAsync(root, page);
            await page.PendingActivation;
            DesktopFeedback.Requested += Notify;
            try
            {
                var backup = (Button)page.FindName("BackupNowButton");
                Invoke(backup);
                await page.PendingOperation;
                Assert.Single(Directory.GetFiles(fixture.BackupDirectory, "*.db"));
                Assert.Equal(("数据库已备份。", false), Assert.Single(messages));
                Assert.True(backup.IsEnabled);
            }
            finally
            {
                DesktopFeedback.Requested -= Notify;
                await DetachAsync(root, page);
            }
        });

    [Fact]
    public Task DragZonesReadOnlyAfterMounting()
        => UnoHeadlessTestHost.RunAsync(async _ =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new PersonalFeatureStateStore(fixture.Factory);
            await store.SaveDragZoneConfigAsync([new() { Id = "saved", Label = "保存区域" }]);
            var page = new DragZoneSettingsPage(store, NullLogger<DragZoneSettingsPage>.Instance);
            await Task.Delay(100);
            var zones = Assert.IsType<List<DragZoneConfig>>(typeof(DragZoneSettingsPage).GetField("_dragZones", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page));
            Assert.DoesNotContain(zones, zone => zone.Id == "saved");
        });

    [Fact]
    public Task DragZoneChangesFinishAndReturnLoadsTheLastQueuedSnapshot()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new PersonalFeatureStateStore(fixture.Factory);
            var page = new DragZoneSettingsPage(store, NullLogger<DragZoneSettingsPage>.Instance);
            await AttachAsync(root, page); await page.PendingActivation;
            using (var blocker = await LockDatabaseAsync(fixture))
            {
                page.SetBounds("tl", 0.2, 0.3, 0.4, 0.4);
                page.SetBounds("tl", 0.7, 0.8, 0.5, 0.5);
                Assert.False(page.PendingOperation.IsCompleted);
                await DetachAsync(root, page); await AttachAsync(root, page);
                Assert.False(page.PendingActivation.IsCompleted);
            }
            try
            {
                await page.PendingActivation; await page.PendingOperation;
                var zone = (await store.LoadDragZoneConfigAsync()).Single(z => z.Id == "tl");
                Assert.Equal(0.5, zone.XPercent); Assert.Equal(0.5, zone.YPercent);
                Assert.Equal(0.5, zone.WidthPercent);
                Assert.Equal(4, ((ItemsControl)page.FindName("ZoneConfigList")).Items.Count);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    public Task DragZoneSettingsShowOnlyUsableActionsAndKeepOldAssignmentsUntilEdited()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new PersonalFeatureStateStore(fixture.Factory);
            await store.SaveDragZoneConfigAsync([new() { Id = "old", Action = DragAction.PlanToWatch }]);
            var page = new DragZoneSettingsPage(store, NullLogger<DragZoneSettingsPage>.Instance);
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                root.UpdateLayout();
                var choice = Find<ComboBox>(page, _ => true);
                var actions = choice.Items.Cast<string>().ToList();
                Assert.DoesNotContain("补番", actions);
                Assert.Equal("禁用", choice.SelectedItem);
                var visual = Assert.IsType<Border>(Assert.Single(((Canvas)page.FindName("PreviewCanvas")).Children));
                Assert.Equal("禁用", Assert.IsType<TextBlock>(visual.Child).Text);
                Assert.Equal(DragAction.PlanToWatch, (await store.LoadDragZoneConfigAsync()).Single().Action);

                choice.SelectedIndex = actions.IndexOf("不感兴趣");
                await page.PendingOperation;
                Assert.Equal(DragAction.NotInterested, (await store.LoadDragZoneConfigAsync()).Single().Action);
                Assert.Equal("不感兴趣", Assert.IsType<TextBlock>(visual.Child).Text);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    public Task DragZoneSettingsStopAtTwentyAndReenableAddingAfterDeletion()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new PersonalFeatureStateStore(fixture.Factory);
            await store.SaveDragZoneConfigAsync(Enumerable.Range(1, 19)
                .Select(i => new DragZoneConfig { Id = $"zone{i}" }).ToList());
            var page = new DragZoneSettingsPage(store, NullLogger<DragZoneSettingsPage>.Instance);
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                var add = (Button)page.FindName("AddZoneButton");
                Assert.True(add.IsEnabled);
                Invoke(add);
                await page.PendingOperation;
                Assert.Equal(20, (await store.LoadDragZoneConfigAsync()).Count);
                Assert.False(add.IsEnabled);
                root.UpdateLayout();
                Invoke(Find<Button>(page, b => Equals(b.Content, "删除")));
                await page.PendingOperation;
                Assert.True(add.IsEnabled);
                Assert.Equal(19, (await store.LoadDragZoneConfigAsync()).Count);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    public Task DragZoneAddDeleteAndResetAreSavedImmediately()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new PersonalFeatureStateStore(fixture.Factory);
            var page = new DragZoneSettingsPage(store, NullLogger<DragZoneSettingsPage>.Instance);
            try
            {
                await AttachAsync(root, page); await page.PendingActivation;
                Invoke((Button)page.FindName("AddZoneButton")); await page.PendingOperation;
                Assert.Equal(5, (await store.LoadDragZoneConfigAsync()).Count);
                await Task.Delay(20); root.UpdateLayout();
                Invoke(Find<Button>(page, b => b.Content as string == "删除")); await page.PendingOperation;
                Assert.Equal(4, (await store.LoadDragZoneConfigAsync()).Count);
                Invoke(Find<Button>(page, b => b.Content as string == "恢复默认")); await page.PendingOperation;
                Assert.Equal(DragZoneConfig.GetDefaults().Select(z => z.Id), (await store.LoadDragZoneConfigAsync()).Select(z => z.Id));
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    public Task CancelledPickerAndDuplicateExportKeepDataUntouched()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var page = fixture.DataSettings();
            var choice = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            page.SelectFileAsync = (_, _) => { calls++; return choice.Task; };
            try
            {
                await AttachAsync(root, page); await page.PendingActivation;
                var export = (Button)page.FindName("ExportButton");
                var progress = (ProgressRing)page.FindName("DataProgress");
                var clear = (Button)page.FindName("ClearCacheButton");
                double RowTop()
                {
                    root.UpdateLayout();
                    return clear.TransformToVisual(page).TransformPoint(default).Y;
                }
                var before = RowTop();
                Assert.False(progress.IsActive);
                Assert.Equal(Visibility.Collapsed, progress.Visibility);
                Invoke(export);
                Assert.True(progress.IsActive);
                Assert.Equal(Visibility.Visible, progress.Visibility);
                Assert.Equal(before, RowTop());
                Assert.Throws<Microsoft.UI.Xaml.Automation.ElementNotEnabledException>(() => Invoke(export));
                typeof(DataManagementSettingsPage).GetMethod("OnExportClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(page, [export, new RoutedEventArgs()]);
                Assert.False(export.IsEnabled); Assert.Equal(1, calls);
                choice.SetResult(null); await page.PendingOperation;
                Assert.False(progress.IsActive);
                Assert.Equal(Visibility.Collapsed, progress.Visibility);
                Assert.Equal(before, RowTop());
                Assert.True(export.IsEnabled); Assert.Empty(Directory.GetFiles(fixture.BackupDirectory));
            }
            finally { choice.TrySetResult(null); await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    public Task AJsonImportCancelsBeforeConfirmationAndCommitsAfterConfirmation()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            await archive.UpsertArchiveAsync(1, "作品1", 7, "笔记");
            var export = new ExportService(fixture.Factory);
            var path = Path.Combine(Path.GetDirectoryName(fixture.DatabasePath)!, "synthetic.json");
            await File.WriteAllTextAsync(path, await export.ExportAsync());
            var page = fixture.DataSettings(); page.SelectFileAsync = (_, _) => Task.FromResult<string?>(path);
            try
            {
                await AttachAsync(root, page); await page.PendingActivation;
                Invoke((Button)page.FindName("ImportButton"));
                await DialogAsync(page); await DetachAsync(root, page); await page.PendingOperation;
                Assert.Empty(Directory.GetFiles(fixture.BackupDirectory));
                await AttachAsync(root, page); await page.PendingActivation;
                Invoke((Button)page.FindName("ImportButton"));
                var dialog = await DialogAsync(page);
                Invoke(Find<Button>(dialog, b => b.Name == "PrimaryButton"));
                await page.PendingOperation;
                Assert.Single(Directory.GetFiles(fixture.BackupDirectory, "*.db"));
                Assert.Equal("笔记", (await archive.GetArchiveAsync(1))!.SummaryNote);
                Assert.Contains("已导入", ((InfoBar)page.FindName("DataStatus")).Message);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    public Task ExportContinuesAfterAcceptedDestinationAndReturningWaitsForIt()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var page = fixture.DataSettings();
            var path = Path.Combine(Path.GetDirectoryName(fixture.DatabasePath)!, "export.json");
            page.SelectFileAsync = (_, _) => Task.FromResult<string?>(path);
            await AttachAsync(root, page); await page.PendingActivation;
            using (var blocker = await LockDatabaseAsync(fixture))
            {
                Invoke((Button)page.FindName("ExportButton"));
                Assert.False(page.PendingOperation.IsCompleted);
                await DetachAsync(root, page); await AttachAsync(root, page);
                Assert.False(page.PendingActivation.IsCompleted);
            }
            try
            {
                await page.PendingActivation;
                Assert.NotNull(await new PersonalDataTransferService(fixture.Factory, new ExportService(fixture.Factory), null!, null!)
                    .PreviewJsonAsync(await File.ReadAllTextAsync(path)));
                Assert.True(((Button)page.FindName("ExportButton")).IsEnabled);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    private static async Task<ContentDialog> DialogAsync(DataManagementSettingsPage page)
    {
        var field = typeof(DataManagementSettingsPage).GetField("_dialog", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (field.GetValue(page) is null && DateTime.UtcNow < deadline) await Task.Delay(10);
        var dialog = Assert.IsType<ContentDialog>(field.GetValue(page)); await Task.Delay(20); return dialog;
    }

    [Fact]
    public Task InvalidImportShowsAnErrorAndRestoresActions()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var path = Path.Combine(Path.GetDirectoryName(fixture.DatabasePath)!, "invalid.json");
            await File.WriteAllTextAsync(path, "{");
            var page = fixture.DataSettings(); page.SelectFileAsync = (_, _) => Task.FromResult<string?>(path);
            try
            {
                await AttachAsync(root, page); await page.PendingActivation;
                Invoke((Button)page.FindName("ImportButton")); await page.PendingOperation;
                Assert.True(((InfoBar)page.FindName("DataStatus")).IsOpen);
                Assert.Equal(InfoBarSeverity.Error, ((InfoBar)page.FindName("DataStatus")).Severity);
                Assert.True(((Button)page.FindName("ImportButton")).IsEnabled);
                Assert.Empty(Directory.GetFiles(fixture.BackupDirectory));
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent11, 1.25, 18, 47, 1920)]
    [InlineData(DesktopVisualStyle.Fluent10, 1.0, 16, 39, 1920)]
    [InlineData(DesktopVisualStyle.Paper, 2.0, 32, 78, 1920)]
    [InlineData(DesktopVisualStyle.Fluent11, 2.0, 32, 78, 768)]
    public Task ScreenshotFeedbackFitsTheClientAreaBeforeShowing(
        DesktopVisualStyle visual, double scale, int frameWidth, int frameHeight, int workWidth)
        => DesktopInteractionRenderTests.WithThemeAsync(visual, false, async root =>
        {
            await using var preview = new DesktopManagedImageLifetimeTests.CachedImage(false, 240, 135);
            var shot = new AnimeScreenshot("sample", preview.Path, "synthetic", DateTimeOffset.Now,
                "合成画面", "测试", 240, 135, 1, null, null, null, "", true);
            var area = new Windows.Graphics.RectInt32(-workWidth, 24, workWidth, 1024);
            var frame = new Windows.Graphics.SizeInt32(frameWidth, frameHeight);
            foreach (var error in new string?[] { null, "窗口暂时无法捕获", new string('字', 102) })
            {
                var card = CaptureFeedbackWindow.CreateContent(error is null ? shot : null, error, out _);
                var box = CaptureFeedbackWindow.GetPlacement(card, area, frame, scale);
                var width = (box.Width - frame.Width) / scale;
                var height = (box.Height - frame.Height) / scale;
                card.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
                Assert.True(height >= card.DesiredSize.Height - .01,
                    $"截图提示可用高度 {height:F1}，实际需要 {card.DesiredSize.Height:F1}，缩放 {scale}");
                card.Width = width;
                card.Height = height;
                root.Children.Add(card);
                try
                {
                    root.UpdateLayout();
                    var labels = UnoVisualEvidence.Descendants(card).OfType<TextBlock>().ToArray();
                    Assert.Equal(2, labels.Length);
                    foreach (var label in labels)
                    {
                        var corner = label.TransformToVisual(card).TransformPoint(new(label.ActualWidth, label.ActualHeight));
                        Assert.InRange(corner.X, 1, width - card.Padding.Right + 1);
                        Assert.InRange(corner.Y, 1, height - card.Padding.Bottom + 1);
                    }
                }
                finally { root.Children.Remove(card); }
            }
        });

    [Fact]
    public Task ScreenshotFeedbackUsesTheSameThemeAndReadableErrorContent()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var content = CaptureFeedbackWindow.CreateContent(null, "窗口暂时无法捕获", out var image);
            root.Children.Add(content); root.UpdateLayout();
            Assert.Null(image);
            Assert.Same(Application.Current.Resources["AniMeidoCardStyle"], content.Style);
            Assert.Equal("截图失败", Find<TextBlock>(content, text => text.Text == "截图失败").Text);
            Assert.Equal("窗口暂时无法捕获", Find<TextBlock>(content, text => text.Text == "窗口暂时无法捕获").Text);
            await Task.CompletedTask;
        });
}
