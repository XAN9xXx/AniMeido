using AniMeido.App.Services;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Views;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopBackNavigationTests;
using static AniMeido.Desktop.Tests.DesktopTestPages;

namespace AniMeido.Desktop.Tests;

public sealed partial class DesktopFluentPageTransitionTests
{
    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10, false)]
    [InlineData(DesktopVisualStyle.Fluent11, false)]
    [InlineData(DesktopVisualStyle.Fluent10, true)]
    [InlineData(DesktopVisualStyle.Fluent11, true)]
    public Task FluentInputRejectsAnEarlyPressEvenIfReleasedOverTheVisiblePoster(DesktopVisualStyle style, bool hold)
        => InShellAsync(style, true, async scene =>
        {
            scene.ClickSidebar(3);
            await scene.UntilRestAsync();
            var calendar = scene.Frame;
            Assert.IsType<CurrentSeasonPage>(calendar.Content);
            var mouse = scene.Mouse;
            scene.ClickSidebar(2);
            var incoming = scene.Frame;
            var catalog = Assert.IsType<PastSeasonPage>(incoming.Content);
            AnimeCard? poster = null;
            await UnoVisualEvidence.WaitForAsync(() => incoming.RenderTransform is CompositeTransform &&
                (poster = UnoVisualEvidence.Descendants(catalog).OfType<AnimeCard>()
                    .FirstOrDefault(c => c.IsLoaded && c.ActualWidth > 0 && c.Anime?.ID == 42)) != null);
            Assert.NotNull(poster);
            var presses = 0;
            poster.PointerPressed += (_, _) => presses++;
            var start = incoming.Opacity;
            Assert.InRange(start, 0, .49);
            mouse.MoveTo(poster);
            mouse.Press();
            double release;
            try
            {
                if (hold) await UnoVisualEvidence.WaitForAsync(() => incoming.Opacity >= .55);
                release = incoming.Opacity;
            }
            finally { mouse.Release(); }
            Assert.True(ReferenceEquals(catalog, scene.Frame.Content),
                $"番剧库尚未接手时点进了详情，按下 {start:F3}，抬起 {release:F3}");
            Assert.Equal(0, presses);
            Assert.False(scene.Navigation.CanGoBack);
            await scene.UntilMovingAsync(_ => incoming.Opacity >= .55);
            Assert.False(calendar.IsHitTestVisible);
            Assert.True(incoming.IsHitTestVisible);
            mouse.Click(poster);
            Assert.IsType<AnimeDetailPage>(scene.Frame.Content);
            await scene.UntilRestAsync();
        }, CatalogSource());

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    public Task FluentInputDoesNotTransferAHeldPressFromTheOutgoingPage(DesktopVisualStyle style)
        => InShellAsync(style, true, async scene =>
        {
            var old = scene.Frame;
            var action = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
            ((Page)old.Content).Content = action;
            await UnoVisualEvidence.WaitForAsync(() => action.IsLoaded && action.ActualWidth > 0);
            var clicks = 0;
            action.Click += (_, _) => clicks++;
            var mouse = scene.Mouse;
            mouse.MoveTo(action);
            mouse.Press();
            try
            {
                Assert.True(action.IsPressed);
                // 鼠标仍在上一页按住，转场由另一个入口发起，不能同时用它点击侧栏。
                scene.Navigation.NavigateTopLevel(typeof(PastSeasonPage));
                await scene.UntilMovingAsync(_ => scene.Frame.Opacity >= .55);
                Assert.False(old.IsHitTestVisible);
                action.Focus(FocusState.Keyboard);
                Assert.NotSame(action, FocusManager.GetFocusedElement(scene.Shell.XamlRoot!));
                var card = UnoVisualEvidence.Descendants(scene.Frame).OfType<AnimeCard>().First(c => c.IsLoaded && c.Anime?.ID == 42);
                mouse.MoveTo(card);
            }
            finally { mouse.Release(); }
            Assert.Equal(0, clicks);
            Assert.IsType<PastSeasonPage>(scene.Frame.Content);
            await scene.UntilRestAsync();
        }, CatalogSource());

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    public Task FluentInputBlocksFocusOnBothLayersWhenReopeningBeforeHandoff(DesktopVisualStyle style)
        => InShellAsync(style, true, async scene =>
        {
            var home = scene.Frame;
            scene.ClickSidebar(1);
            var list = scene.Frame;
            var query = Assert.IsType<SearchStatePage>(list.Content).Query;
            await scene.UntilMovingAsync(_ => list.Opacity >= .7);
            Assert.True(query.Focus(FocusState.Keyboard));
            scene.ClickSidebar(0);
            await UnoVisualEvidence.WaitForAsync(() => list.Opacity is > 0 and < .35);
            scene.ClickSidebar(1);
            Assert.Same(list, scene.Frame);
            Assert.False(home.IsHitTestVisible);
            query.Focus(FocusState.Keyboard);
            Assert.NotSame(query, FocusManager.GetFocusedElement(scene.Shell.XamlRoot!));
            Assert.False(list.IsHitTestVisible);
            scene.SystemMotion = false;
            scene.Theme.RefreshSystemMotionPreference();
            Assert.True(scene.AtRest);
            Assert.True(query.Focus(FocusState.Keyboard));
            Assert.Null(home.Content);
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    public async Task FluentInputWaitsForTheLoadingPageToTakeOverAfterTimeout(DesktopVisualStyle style)
    {
        var result = new TaskCompletionSource<List<Anime>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = CatalogSource();
        source.Seasonal = _ => result.Task;
        await InShellAsync(style, true, async scene =>
        {
            var old = scene.Frame;
            scene.ClickSidebar(2);
            var incoming = scene.Frame;
            var catalog = Assert.IsType<PastSeasonPage>(incoming.Content);
            var button = (Button)catalog.FindName("SortDirectionButton");
            var mouse = scene.Mouse;
            var clicks = 0;
            button.Click += (_, _) => clicks++;
            try
            {
                await scene.UntilMovingAsync(_ => incoming.Opacity < .5);
                Assert.False(old.IsHitTestVisible);
                button.Focus(FocusState.Keyboard);
                Assert.NotSame(button, FocusManager.GetFocusedElement(scene.Shell.XamlRoot!));
                mouse.Click(button);
                Assert.Equal(0, clicks);
                await scene.UntilMovingAsync(_ => incoming.Opacity >= .55);
                Assert.True(button.Focus(FocusState.Keyboard));
                Assert.Same(button, FocusManager.GetFocusedElement(scene.Shell.XamlRoot!));
                Assert.Equal(FocusState.Keyboard, button.FocusState);
                mouse.Click(button);
                await scene.UntilRestAsync();
                Assert.Equal(1, clicks);
                Assert.Null(old.Content);
            }
            finally { result.TrySetResult([Item(42)]); }
            await UnoVisualEvidence.WaitForAsync(() => catalog.LoadSurface.ReadyTarget != null);
        }, source);
    }
}
