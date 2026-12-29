using AniMeido.App;
using AniMeido.App.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static AniMeido.Desktop.Tests.DesktopTestShell;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTestPages;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopBackNavigationTests
{
    [Fact]
    public Task OpeningAnotherDetailAndGoingBackRestoresTheFirstDetailInstance()
        => UnoHeadlessTestHost.RunAsync(root =>
        {
            using var provider = new ServiceCollection().BuildServiceProvider();
            var navigation = new NavigationService(new PageFactory(provider), NullLogger<NavigationService>.Instance);
            var frame = new Frame();
            root.Children.Add(frame);
            navigation.Initialize(frame);
            navigation.Navigate(typeof(DetailStatePage), 1);
            var original = Assert.IsType<DetailStatePage>(frame.Content);
            navigation.Navigate(typeof(DetailStatePage), 2);
            Assert.NotSame(original, frame.Content);
            navigation.GoBack();
            Assert.Same(original, frame.Content);
            Assert.False(navigation.CanGoBack);
            return Task.CompletedTask;
        });

    [Fact]
    public Task NavigationPublishesTheCompletedKindInsideTheExistingCallback()
        => UnoHeadlessTestHost.RunAsync(root =>
        {
            using var provider = new ServiceCollection().BuildServiceProvider();
            var navigation = new NavigationService(new PageFactory(provider), NullLogger<NavigationService>.Instance);
            var frame = new Frame();
            root.Children.Add(frame);
            navigation.Initialize(frame);
            var observed = new List<DesktopNavigationKind>();
            navigation.Navigated += _ => observed.Add(navigation.LastNavigationKind);
            navigation.NavigateTopLevel(typeof(SearchStatePage));
            navigation.Navigate(typeof(DetailStatePage), 42);
            navigation.Navigate(typeof(DetailStatePage), 42);
            Assert.Throws<InvalidOperationException>(() => navigation.NavigateTopLevel(typeof(string)));
            navigation.GoBack();
            navigation.GoBack();
            Assert.Equal(new[] { DesktopNavigationKind.TopLevel, DesktopNavigationKind.Forward, DesktopNavigationKind.Back }, observed);
            return Task.CompletedTask;
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Paper)]
    public Task ActualShellBackButtonRestoresThePreviousPageInstanceAndItsState(DesktopVisualStyle visual)
        => InShellAsync(visual, motion: true, async scene =>
        {
            var navigation = scene.Navigation;
            var button = (Button)scene.Shell.FindName("BackButton");
            navigation.NavigateTopLevel(typeof(SearchStatePage));
            var first = Assert.IsType<SearchStatePage>(scene.Frame.Content);
            await scene.UntilRestAsync();
            first.Query.Text = "保留的搜索";
            first.Scroll.ChangeView(null, 180, null, true);
            await UnoVisualEvidence.WaitForAsync(() => first.Scroll.VerticalOffset > 0);
            var offset = first.Scroll.VerticalOffset;
            navigation.Navigate(typeof(DetailStatePage), 42);
            await scene.UntilRestAsync();
            Assert.True(navigation.CanGoBack);
            Assert.True(button.IsEnabled);

            await scene.BackToAsync(first);
            await scene.UntilRestAsync();

            Assert.Same(first, scene.Frame.Content);
            Assert.Equal("保留的搜索", first.Query.Text);
            Assert.Equal(offset, first.Scroll.VerticalOffset);
            Assert.False(navigation.CanGoBack);
            Assert.False(button.IsEnabled);
            Assert.Equal(typeof(SearchStatePage), navigation.CurrentPageType);
        }, appearance: "Dark");

    [Fact]
    public Task CancelledTitleBarCloseKeepsTheActivePageAndNavigationUsable()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            await using var theme = new ThemeService(new DesktopSettingsStore(fixture));
            using var provider = new ServiceCollection().BuildServiceProvider();
            var navigation = new NavigationService(new PageFactory(provider), NullLogger<NavigationService>.Instance);
            bool keepInTray = true;
            int requests = 0;
            var window = new MainWindow(new PluginContributionRegistry(), navigation, theme, null!,
                new MainWindowDragDropAdapter(() => null!), closeRequested: args =>
                {
                    requests++;
                    args.Handled = keepInTray;
                });
            try
            {
                navigation.NavigateTopLevel(typeof(SearchStatePage));
                var frame = Assert.IsType<Frame>(Assert.IsType<Grid>(window.Content).FindName("ContentFrame"));
                var page = Assert.IsType<SearchStatePage>(frame.Content);
                window.Close();

            Assert.Equal(1, requests);
            Assert.Same(page, frame.Content);
                navigation.Navigate(typeof(DetailStatePage));
                Assert.IsType<DetailStatePage>(frame.Content);
            }
            finally { keepInTray = false; window.Close(); }
        });
}
