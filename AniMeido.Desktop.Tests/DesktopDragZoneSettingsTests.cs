using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTestPages;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopDragZoneSettingsTests
{
    [Fact]
    public Task DragZonesArePopulatedOnMountUsingTheLatestSavedLayout()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new PersonalFeatureStateStore(fixture.Factory);
            await store.SaveDragZoneConfigAsync([new() { Id = "old" }]);
            var page = new DragZoneSettingsPage(store, NullLogger<DragZoneSettingsPage>.Instance);
            var canvas = (Canvas)page.FindName("PreviewCanvas");
            await store.SaveDragZoneConfigAsync([new() { Id = "saved", Label = "保存区域" }]);

            Assert.Empty(canvas.Children);
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                Assert.Equal("saved", Assert.IsType<Border>(Assert.Single(canvas.Children)).Tag);
            }
            finally { await DetachAsync(root, page); }
        });

    [Fact]
    public Task ImportedZonesWithTheSameIdCanBeEditedIndependently()
        => WithZonesAsync(null, async editor =>
        {
            await DetachAsync(editor.Root, editor.Page);
            await new ExportService(editor.Fixture.Factory).ImportAsync("""
                {"schemaVersion":6,"idSpace":"animeido-public","tracking":[],"dragZones":[
                 {"id":"corner","label":"左","action":3},{"id":"corner","label":"右","xPercent":0.75}]}
                """);
            await AttachAsync(editor.Root, editor.Page);
            await editor.Page.PendingActivation;
            editor.Root.UpdateLayout();
            Assert.Equal(2, editor.Preview.Children.Count);
            var right = editor.Preview.Children.OfType<Border>().Single(zone => Canvas.GetLeft(zone) > 0);
            Assert.True(right.Focus(FocusState.Keyboard));
            editor.Input.Key(VirtualKey.Enter);
            await editor.Page.PendingOperation;

            var saved = await editor.ReadAsync();
            Assert.Equal(("corner", "左", DragAction.NotInterested), (saved[0].Id, saved[0].Label, saved[0].Action));
            Assert.Equal((right.Tag, "右", .75), (saved[1].Id, saved[1].Label, saved[1].XPercent));
            Assert.NotEqual(DragAction.None, saved[1].Action);
        });

    [Theory]
    [InlineData(.5, .5, .10, .10, .40, .40, .25, .25)]
    [InlineData(0, 0, .10, .10, .40, .40, .15, .15)]
    [InlineData(1, 1, .10, .10, .30, .30, .35, .35)]
    [InlineData(0, .5, .10, .10, .40, .30, .15, .25)]
    [InlineData(.5, 1, .10, .10, .30, .30, .25, .35)]
    [InlineData(1, 1, .40, -.20, .30, .30, .60, .08)]
    public Task PreviewDragUsesTheOriginalGripAndOnlySavesOnRelease(double gripX, double gripY,
        double dx, double dy, double x, double y, double width, double height)
        => WithZonesAsync([new()
        {
            Id = "edit", XPercent = .30, YPercent = .30, WidthPercent = .25, HeightPercent = .25,
            Action = DragAction.Following,
        }], async editor =>
        {
            var canvas = editor.Preview;
            var zone = Assert.IsType<Border>(Assert.Single(canvas.Children));
            var mouse = editor.Input;
            // 用真实像素命中边缘，分两次移动，以区分从按下位置计算与重复叠加偏移。
            var startX = Canvas.GetLeft(zone) + 8 + gripX * (zone.ActualWidth - 16);
            var startY = Canvas.GetTop(zone) + 8 + gripY * (zone.ActualHeight - 16);
            var before = editor.Page.PendingOperation;
            mouse.MoveTo(canvas, startX, startY);
            mouse.Press();
            try
            {
                mouse.MoveTo(canvas, startX + dx * canvas.ActualWidth / 2, startY + dy * canvas.ActualHeight / 2);
                mouse.MoveTo(canvas, startX + dx * canvas.ActualWidth, startY + dy * canvas.ActualHeight);
                Assert.Same(before, editor.Page.PendingOperation);
                AssertNear(x, Canvas.GetLeft(zone), canvas.ActualWidth);
                AssertNear(y, Canvas.GetTop(zone), canvas.ActualHeight);
                AssertNear(width, zone.Width, canvas.ActualWidth);
                AssertNear(height, zone.Height, canvas.ActualHeight);
            }
            finally { mouse.Release(); }

            await editor.Page.PendingOperation;
            var saved = Assert.Single(await editor.ReadAsync());
            Assert.Equal(DragAction.Following, saved.Action);
            Assert.Equal(Canvas.GetLeft(zone), saved.XPercent * canvas.ActualWidth, 3);
            Assert.Equal(Canvas.GetTop(zone), saved.YPercent * canvas.ActualHeight, 3);
            Assert.Equal(zone.Width, saved.WidthPercent * canvas.ActualWidth, 3);
            Assert.Equal(zone.Height, saved.HeightPercent * canvas.ActualHeight, 3);

            static void AssertNear(double fraction, double pixels, double extent)
                => Assert.InRange(Math.Abs(pixels - fraction * extent), 0, 1.1);
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task LosingCaptureBeforeReleaseDiscardsThePreviewEvenWhenThePointerLeavesTheZone(bool outside)
        => WithZonesAsync(null, async editor =>
        {
            var zone = editor.Zone("tl");
            var canvas = editor.Preview;
            var mouse = editor.Input;
            var previous = editor.Page.PendingOperation;

            mouse.MoveTo(zone);
            mouse.Press();
            try
            {
                mouse.MoveTo(canvas, canvas.ActualWidth / 2, canvas.ActualHeight / 2);
                Assert.True(Canvas.GetLeft(zone) > 0);
                editor.Root.UpdateLayout();
                await UnoVisualEvidence.NextFrameAsync();
                Assert.Single(zone.PointerCaptures);
                zone.ReleasePointerCaptures();
                Assert.Empty(zone.PointerCaptures);
                if (outside) mouse.MoveTo(canvas, canvas.ActualWidth * .65, canvas.ActualHeight * .12);
            }
            finally { mouse.Release(); }
            await UnoVisualEvidence.NextFrameAsync();

            Assert.Equal(0, Canvas.GetLeft(zone));
            Assert.Equal(0, Canvas.GetTop(zone));
            Assert.Same(previous, editor.Page.PendingOperation);
            Assert.True(zone.Focus(FocusState.Keyboard));
            mouse.Key(VirtualKey.Right);
            await editor.Page.PendingOperation;
            var saved = (await editor.ReadAsync()).Single(z => z.Id == "tl");
            Assert.Equal(DragAction.NotInterested, saved.Action);
            Assert.Equal((.01, 0d), (saved.XPercent, saved.YPercent));
        });

    [Fact]
    public Task MovingFocusAwayCancelsAnUnreleasedPreviewAndTheNextClickStillCyclesOnce()
        => WithZonesAsync([new() { Id = "test" }], async editor =>
        {
            var zone = editor.Zone("test");
            var mouse = editor.Input;
            var previous = editor.Page.PendingOperation;
            mouse.MoveTo(zone);
            mouse.Press();
            try
            {
                mouse.MoveTo(editor.Preview, editor.Preview.ActualWidth / 2, editor.Preview.ActualHeight / 2);
                Assert.True(Canvas.GetLeft(zone) > 0);
                zone.ReleasePointerCaptures();
                Assert.True(((Button)editor.Page.FindName("AddZoneButton")).Focus(FocusState.Keyboard));
                await UnoVisualEvidence.NextFrameAsync();
                Assert.Equal(0, Canvas.GetLeft(zone));
            }
            finally { mouse.Release(); }
            Assert.Same(previous, editor.Page.PendingOperation);

            editor.Root.UpdateLayout();
            mouse.Click(zone);
            await editor.Page.PendingOperation;
            var saved = Assert.Single(await editor.ReadAsync());
            Assert.Equal((0d, 0d), (saved.XPercent, saved.YPercent));
            Assert.Equal(DragAction.Watching, saved.Action);
        });

    [Fact]
    public Task AKeyboardEditAfterLostCaptureCannotPersistAnUnreleasedDrag()
        => WithZonesAsync(null, async editor =>
        {
            var zone = editor.Zone("tl");
            var mouse = editor.Input;
            mouse.MoveTo(zone);
            mouse.Press();
            try
            {
                mouse.MoveTo(editor.Preview, editor.Preview.ActualWidth / 2, editor.Preview.ActualHeight / 2);
                Assert.True(Canvas.GetLeft(zone) > 0);
                zone.ReleasePointerCaptures();
                mouse.Key(VirtualKey.Right);
                await editor.Page.PendingOperation;
                var saved = (await editor.ReadAsync()).Single(z => z.Id == "tl");
                Assert.Equal((.01, 0d), (saved.XPercent, saved.YPercent));
            }
            finally { mouse.Release(); }
        });

    [Fact]
    public Task LeavingDuringADragDiscardsThePreviewWithoutSavingOrCyclingItsAction()
        => WithZonesAsync(null, async editor =>
        {
            var zone = editor.Zone("tl");
            var canvas = editor.Preview;
            var mouse = editor.Input;
            var previous = editor.Page.PendingOperation;

            mouse.MoveTo(zone);
            mouse.Press();
            try
            {
                mouse.MoveTo(canvas, canvas.ActualWidth / 2, canvas.ActualHeight / 2);
                Assert.True(Canvas.GetLeft(zone) > 0);
                await DetachAsync(editor.Root, editor.Page);
            }
            finally { mouse.Release(); }

            Assert.Same(previous, editor.Page.PendingOperation);
            Assert.Equal(0, Canvas.GetLeft(zone));
            Assert.Equal(0, Canvas.GetTop(zone));
            var saved = (await editor.ReadAsync()).Single(z => z.Id == "tl");
            Assert.Equal(DragAction.NotInterested, saved.Action);
            Assert.Equal((0d, 0d), (saved.XPercent, saved.YPercent));
        });

    [Fact]
    public Task ShiftArrowsResizeTheFocusedZoneWithoutMovingItsOrigin()
        => WithZonesAsync(null, async editor =>
        {
            var zone = editor.Zone("tl");
            Assert.True(zone.Focus(FocusState.Keyboard));
            var keyboard = editor.Input;

            keyboard.KeyDown(VirtualKey.Shift);
            try
            {
                keyboard.Key(VirtualKey.Right);
                keyboard.Key(VirtualKey.Up);
            }
            finally { keyboard.KeyUp(VirtualKey.Shift); }
            await editor.Page.PendingOperation;

            var saved = (await editor.ReadAsync()).Single(z => z.Id == "tl");
            Assert.Equal((0d, 0d), (saved.XPercent, saved.YPercent));
            Assert.Equal((.26, .24), (saved.WidthPercent, saved.HeightPercent));
        });

    [Fact]
    public Task ReopeningAfterQueuedArrowKeysLoadsTheLastClampedPosition()
        => WithZonesAsync([new()
        {
            Id = "tl", XPercent = .49, YPercent = .49, WidthPercent = .50, HeightPercent = .50,
        }, .. DragZoneConfig.GetDefaults().Skip(1)], async editor =>
        {
            var visual = editor.Zone("tl");
            Assert.True(visual.Focus(FocusState.Keyboard));
            var keyboard = editor.Input;
            using (var blocker = await LockDatabaseAsync(editor.Fixture))
            {
                keyboard.Key(VirtualKey.Right);
                keyboard.Key(VirtualKey.Down);
                keyboard.Key(VirtualKey.Right);
                Assert.False(editor.Page.PendingOperation.IsCompleted);
                await DetachAsync(editor.Root, editor.Page);
                await AttachAsync(editor.Root, editor.Page);
                Assert.False(editor.Page.PendingActivation.IsCompleted);
            }

            await editor.Page.PendingActivation;
            await editor.Page.PendingOperation;
            var zone = (await editor.ReadAsync()).Single(z => z.Id == "tl");
            Assert.Equal(0.5, zone.XPercent);
            Assert.Equal(0.5, zone.YPercent);
            Assert.Equal(0.5, zone.WidthPercent);
            Assert.Equal(4, ((ItemsControl)editor.Page.FindName("ZoneConfigList")).Items.Count);
        });

    [Fact]
    public Task DragZoneSettingsShowOnlyUsableActionsAndKeepOldAssignmentsUntilEdited()
        => WithZonesAsync([new() { Id = "old", Action = DragAction.PlanToWatch }], async editor =>
        {
            var choice = Find<ComboBox>(editor.Page, _ => true);
            var actions = choice.Items.Cast<string>().ToList();
            Assert.DoesNotContain("补番", actions);
            Assert.Equal("禁用", choice.SelectedItem);
            var visual = editor.Zone("old");
            Assert.Equal("禁用", Assert.IsType<TextBlock>(visual.Child).Text);
            Assert.Equal(DragAction.PlanToWatch, (await editor.ReadAsync()).Single().Action);

            choice.SelectedIndex = actions.IndexOf("不感兴趣");
            await editor.Page.PendingOperation;
            Assert.Equal(DragAction.NotInterested, (await editor.ReadAsync()).Single().Action);
            Assert.Equal("不感兴趣", Assert.IsType<TextBlock>(visual.Child).Text);
        });

    [Fact]
    public Task DragZoneSettingsStopAtTwentyAndReenableAddingAfterDeletion()
        => WithZonesAsync(Enumerable.Range(1, 19).Select(i => new DragZoneConfig { Id = $"zone{i}" }).ToList(), async editor =>
        {
            var add = (Button)editor.Page.FindName("AddZoneButton");
            Assert.True(add.IsEnabled);
            Invoke(add);
            await editor.Page.PendingOperation;
            Assert.Equal(20, (await editor.ReadAsync()).Count);
            Assert.False(add.IsEnabled);
            editor.Root.UpdateLayout();
            Invoke(Find<Button>(editor.Page, b => Equals(b.Content, "删除")));
            await editor.Page.PendingOperation;
            Assert.True(add.IsEnabled);
            Assert.Equal(19, (await editor.ReadAsync()).Count);
        });

    [Fact]
    public Task DragZoneAddDeleteAndResetAreSavedImmediately()
        => WithZonesAsync(null, async editor =>
        {
            Invoke((Button)editor.Page.FindName("AddZoneButton")); await editor.Page.PendingOperation;
            Assert.Equal(5, (await editor.ReadAsync()).Count);
            editor.Root.UpdateLayout();
            Invoke(Find<Button>(editor.Page, b => b.Content as string == "删除")); await editor.Page.PendingOperation;
            Assert.Equal(4, (await editor.ReadAsync()).Count);
            Invoke(Find<Button>(editor.Page, b => b.Content as string == "恢复默认")); await editor.Page.PendingOperation;
            Assert.Equal(DragZoneConfig.GetDefaults().Select(z => z.Id), (await editor.ReadAsync()).Select(z => z.Id));
        });

    private static Task WithZonesAsync(List<DragZoneConfig>? initial, Func<Editor, Task> test)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new PersonalFeatureStateStore(fixture.Factory);
            if (initial != null) await store.SaveDragZoneConfigAsync(initial);
            var page = new DragZoneSettingsPage(store, NullLogger<DragZoneSettingsPage>.Instance);
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                root.UpdateLayout();
                // 画布的首轮 SizeChanged 会重排子项；命中测试要使用这一帧后的边界。
                await UnoVisualEvidence.NextFrameAsync();
                root.UpdateLayout();
                await test(new(root, fixture, store, page));
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    private sealed record Editor(Grid Root, Fixture Fixture, PersonalFeatureStateStore Store, DragZoneSettingsPage Page)
    {
        internal DesktopTestMouse Input { get; } = new(Root, 12);
        internal Canvas Preview => (Canvas)Page.FindName("PreviewCanvas");
        internal Border Zone(string id) => Find<Border>(Preview, border => Equals(border.Tag, id));
        internal Task<List<DragZoneConfig>> ReadAsync() => Store.LoadDragZoneConfigAsync();
    }
}
