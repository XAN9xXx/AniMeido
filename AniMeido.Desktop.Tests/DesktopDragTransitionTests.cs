using AniMeido.App.Services;
using AniMeido.Contracts.DragDrop;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System.Reflection;
using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.DataTransfer.DragDrop.Core;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopDragTransitionTests
{
    [Fact]
    public Task StandardDragUsesTheRetainedCanvasAndItsOwnExclusionsAfterReversal()
        => WithDragAsync(async (root, drag) =>
        {
            var (first, canvas) = await MountAsync(root);
            using var original = drag.AttachStandardDragHost(first, canvas, DragAction.Watching);
            var mouse = new DesktopTestMouse(root);
            PointerRoutedEventArgs? pointer = null;
            first.PointerPressed += (_, args) => pointer = args;
            await CheckDragAsync(10);
            var (next, overlay) = await MountAsync(root);
            using var incoming = drag.AttachStandardDragHost(next, overlay, DragAction.NotInterested);
            incoming.Dispose();
            root.Children.Remove(next);
            root.UpdateLayout();
            await CheckDragAsync(30);
            Assert.Empty(overlay.Children);

            async Task CheckDragAsync(int x)
            {
                pointer = null;
                mouse.Click(first, x, 20);
                var data = new DataPackage();
                data.SetText(AnimeCardDragPayloadSerializer.Serialize(new AnimeCardDragPayload { AnimeId = 42, Title = "合成作品" }));
                // 离屏环境没有系统拖放循环。用实际指针位置构造 Uno 事件，调用主窗使用的标准入口。
                var info = Create<CoreDragInfo>(Assert.IsType<PointerRoutedEventArgs>(pointer), data.GetView(), DataPackageOperation.Copy, null!);
                var args = Create<DragEventArgs>(first, info, Create<DragUIOverride>(new CoreDragUIOverride()));
                drag.HandleStandardDragOver(args, first);
                // 一次移动就进入左上角并松手，首个 DragOver 和 Drop 之间没有布局帧。
                Assert.Equal(Visibility.Visible, canvas.Visibility);
                Assert.Equal(["bl", "tl"], canvas.Children.OfType<Border>().Select(zone => (string)zone.Tag).Order().ToArray());
                var topLeft = canvas.Children.OfType<Border>().Single(zone => zone.Tag is "tl");
                var hint = Assert.Single(UnoVisualEvidence.Descendants(topLeft).OfType<TextBlock>(),
                    text => text.Text == DragDropService.GetActionHint(DragAction.NotInterested));
                Assert.Equal(Visibility.Visible, hint.Visibility);
                Assert.True(await drag.HandleStandardDropAsync(args, first));
                Assert.Equal(Visibility.Collapsed, canvas.Visibility);
                Assert.Empty(canvas.Children);
            }

            static T Create<T>(params object[] args) => (T)Activator.CreateInstance(typeof(T),
                BindingFlags.Instance | BindingFlags.NonPublic, null, args, null)!;
        });

    [Fact]
    public Task MiddleAndLowerLeasesMayLeaveInAnyOrderWithoutStealingTheTopHost()
        => WithDragAsync(async (root, drag) =>
        {
            var (first, a) = await MountAsync(root);
            var (second, b) = await MountAsync(root);
            var (third, c) = await MountAsync(root);
            using var one = drag.AttachStandardDragHost(first, a, DragAction.Blocked);
            using var two = drag.AttachStandardDragHost(second, b, DragAction.Completed);
            using var three = drag.AttachStandardDragHost(third, c, DragAction.Watching);
            two.Dispose();
            AssertHost(drag, third, c, DragAction.Watching);
            three.Dispose();
            AssertHost(drag, first, a, DragAction.Blocked);
            using var latest = drag.AttachStandardDragHost(second, b, DragAction.Dropped);
            one.Dispose();
            AssertHost(drag, second, b, DragAction.Dropped);
            latest.Dispose();
            AssertHost(drag, null, null);
        });

    [Fact]
    public Task DuplicateAndPreCloseLeasesCannotDetachAReplacementOnTheSameRoot()
        => WithDragAsync(async (root, drag) =>
        {
            var (host, old) = await MountAsync(root);
            var replacement = new Canvas { Visibility = Visibility.Collapsed };
            host.Children.Add(replacement);
            using var stale = drag.AttachStandardDragHost(host, old, DragAction.NotInterested);
            using var current = drag.AttachStandardDragHost(host, replacement, DragAction.Watching);
            stale.Dispose();
            stale.Dispose();
            AssertHost(drag, host, replacement, DragAction.Watching);
            var (other, overlay) = await MountAsync(root);
            using var incoming = drag.AttachStandardDragHost(other, overlay);
            drag.PrepareForWindowClose();
            AssertHost(drag, null, null);
            Assert.Equal(0, HostCount(drag));
            using var reopened = drag.AttachStandardDragHost(host, old, DragAction.PlanToWatch);
            current.Dispose();
            incoming.Dispose();
            AssertHost(drag, host, old, DragAction.PlanToWatch);
            reopened.Dispose();
            AssertHost(drag, null, null);
            using var superseded = drag.AttachStandardDragHost(host, old);
            using var newest = drag.AttachStandardDragHost(host, replacement);
            Assert.Equal(1, HostCount(drag));
            newest.Dispose();
            AssertHost(drag, null, null);
            Assert.Equal(0, HostCount(drag));
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ChangingTheHostClearsItsOldZonesAndCannotReviveAnUnavailableHost(bool detached)
        => WithDragAsync(async (root, drag) =>
        {
            var (first, old) = await MountAsync(root);
            using var original = drag.AttachStandardDragHost(first, old);
            old.Visibility = Visibility.Visible;
            root.UpdateLayout();
            drag.BuildAndShowZones(old);
            Assert.NotEmpty(old.Children);
            var (other, overlay) = await MountAsync(root);
            using var incoming = drag.AttachStandardDragHost(other, overlay);
            Assert.Empty(old.Children);
            Assert.Equal(Visibility.Collapsed, old.Visibility);
            if (detached) root.Children.Remove(first);
            else first.IsHitTestVisible = false;
            incoming.Dispose();
            AssertHost(drag, null, null);
        });

    private static Task WithDragAsync(Func<Grid, DragDropService, Task> run)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var drag = new DragDropService(new TrackingService(fixture.Factory),
                new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragDropService>.Instance);
            try { await run(root, drag); }
            finally { drag.PrepareForWindowClose(); }
        });

    private static async Task<(Grid Host, Canvas Overlay)> MountAsync(Grid root)
    {
        var overlay = new Canvas { Visibility = Visibility.Collapsed, AllowDrop = true };
        var host = new Grid { Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), Children = { overlay } };
        root.Children.Add(host);
        await UnoVisualEvidence.WaitForAsync(() => host.IsLoaded && overlay.IsLoaded);
        root.UpdateLayout();
        return (host, overlay);
    }

    internal static int HostCount(DragDropService drag)
        => ((System.Collections.ICollection)typeof(DragDropService)
            .GetField("_pageDragHosts", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(drag)!).Count;

    internal static void AssertHost(DragDropService drag, UIElement? root, Panel? overlay, params DragAction[] excluded)
    {
        object? Field(string name) => typeof(DragDropService).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(drag);
        Assert.Same(root, Field("_standardPageRoot"));
        Assert.Same(overlay, Field("_standardOverlay"));
        Assert.Equal(excluded, Assert.IsType<DragAction[]>(Field("_standardExcludeActions")));
    }
}

public sealed partial class DesktopFluentPageTransitionTests
{
    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Paper)]
    public Task DesktopDragTransitionRestoresTheRealSidebarAndDrillInHosts(DesktopVisualStyle style)
        => InShellAsync(style, true, async scene =>
        {
            await OpenCatalogAsync(scene);
            var library = Assert.IsType<PastSeasonPage>(scene.Frame.Content);
            var drag = Assert.IsType<DragDropService>(typeof(PastSeasonPage)
                .GetField("_dragDrop", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(library));
            Check(library);
            scene.ClickSidebar(3);
            if (style == DesktopVisualStyle.Paper) await scene.UntilPaperRevealAsync();
            else await scene.UntilMovingAsync(_ => true);
            Check(Assert.IsType<CurrentSeasonPage>(scene.Frame.Content));
            scene.ClickSidebar(2);
            await scene.UntilRestAsync();
            Assert.Same(library, scene.Frame.Content);
            Check(library);

            scene.Navigation.NavigateTopLevel(typeof(GlobalSearchPage));
            if (style == DesktopVisualStyle.Paper) await scene.UntilPaperRevealAsync();
            else await scene.UntilMovingAsync(_ => true);
            Check(Assert.IsType<GlobalSearchPage>(scene.Frame.Content));
            scene.ClickSidebar(2);
            await scene.UntilRestAsync();
            Assert.Same(library, scene.Frame.Content);
            Check(library);
            Assert.Equal(1, DesktopDragTransitionTests.HostCount(drag));

            scene.ClickSidebar(3);
            await scene.UntilRestAsync();
            var calendar = Assert.IsType<CurrentSeasonPage>(scene.Frame.Content);
            scene.Navigation.Navigate(typeof(PastSeasonPage));
            await scene.UntilMovingAsync(_ => true);
            Check(Assert.IsType<PastSeasonPage>(scene.Frame.Content));
            scene.Navigation.GoBack();
            await scene.UntilRestAsync();
            Assert.Same(calendar, scene.Frame.Content);
            Check(calendar);

            scene.Navigation.NavigateTopLevel(typeof(GlobalSearchPage));
            await scene.UntilRestAsync();
            var search = Assert.IsType<GlobalSearchPage>(scene.Frame.Content);
            await search.PendingActivation;
            scene.Navigation.Navigate(typeof(TagSearchResultPage), "原创");
            await scene.UntilMovingAsync(_ => true);
            var tag = Assert.IsType<TagSearchResultPage>(scene.Frame.Content);
            Check(tag);
            scene.Navigation.GoBack();
            await scene.UntilRestAsync();
            Assert.Same(search, scene.Frame.Content);
            Check(search);
            Assert.Equal(1, DesktopDragTransitionTests.HostCount(drag));
            await Task.WhenAll(tag.PendingActivation, tag.PendingFavorite);

            scene.ClickSidebar(0);
            await scene.UntilRestAsync();
            DesktopDragTransitionTests.AssertHost(drag, null, null);
            Assert.Equal(0, DesktopDragTransitionTests.HostCount(drag));

            void Check(Page page) => DesktopDragTransitionTests.AssertHost(drag, (Grid)page.FindName("RootGrid"),
                (Canvas)page.FindName("DragOverlay"), DragAction.PlanToWatch);
        }, CatalogSource());
}
