using AniMeido.App.Controls;
using AniMeido.App.Services;
using AniMeido.App.Themes;
using AniMeido.App;
using AniMeido.Contracts;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Xunit;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopShellNavigationTests
{
    [Fact]
    public void StartupPrefersTodayOverTheFirstMenuItem()
    {
        var first = PluginNavigationItem.CreatePage("日历", "", "Calendar", typeof(Page));
        var today = PluginNavigationItem.CreatePage("今天", "", "AniMeido.Plugin.Base.Views.TodayPage", typeof(Page));
        Assert.Same(today, MainWindow.SelectInitialPage([first, today]));
    }

    [Fact]
    public void StartupSkipsSettingsAndUnresolvedPages()
    {
        var settings = PluginNavigationItem.CreatePage("插件设置", "", "Settings", typeof(Page), isSettingsPage: true);
        var missing = PluginNavigationItem.CreatePage("缺失页面", "", "Missing");
        var first = PluginNavigationItem.CreatePage("日历", "", "Calendar", typeof(Page));
        Assert.Same(first, MainWindow.SelectInitialPage([settings, missing, first]));
        Assert.Null(MainWindow.SelectInitialPage([settings, missing]));
    }

    [Fact]
    public Task SidebarRebuildKeepsOneSettingsButtonAndCommandsDoNotReplaceTheSelectedPage()
        => DesktopTestShell.InShellAsync(DesktopVisualStyle.Fluent11, motion: false, async scene =>
        {
            var menu = (StackPanel)scene.Shell.FindName("NavigationItems");
            var footer = (StackPanel)scene.Shell.FindName("SettingsItems");
            var registry = scene.Contributions;
            var home = registry.NavigationItems[0];
            var list = registry.NavigationItems[1];
            scene.ClickSidebar(1);
            await UnoVisualEvidence.WaitForAsync(() => scene.Frame.Content is DesktopTestPages.SearchStatePage);
            var selected = scene.Frame.Content;

            var calls = new List<(string Plugin, string Command)>();
            registry.CommandInvoker = (plugin, command) =>
            {
                calls.Add((plugin, command));
                return Task.CompletedTask;
            };
            registry.SetBuiltInItems([list,
                PluginNavigationItem.CreatePage("插件设置", "", "Settings", typeof(Page), isSettingsPage: true),
                PluginNavigationItem.CreatePage("暂不可用", "", "Missing"), home]);
            await UnoVisualEvidence.WaitForAsync(() => menu.Children.Count == 3);
            registry.SetHostedContributions([new("fixture", "refresh", "同步", "\uE895")],
                [new("fixture", "合成插件", "options", "偏好", "")]);
            await UnoVisualEvidence.WaitForAsync(() => menu.Children.Count == 4);

            scene.Shell.UpdateLayout();
            var buttons = menu.Children.Cast<DesktopShellNavigationItem>().ToList();
            Assert.Equal(new[] { "列表", "暂不可用", "首页", "同步" }, buttons.Select(button => button.Caption));
            Assert.False(buttons[1].IsEnabled);
            Assert.Equal("设置", Assert.IsType<DesktopShellNavigationItem>(Assert.Single(footer.Children)).Caption);
            Assert.Equal("\uE895", DesktopTestPages.Find<FontIcon>(buttons[3], _ => true).Glyph);
            scene.ClickSidebar(3);
            Assert.Equal(("fixture", "refresh"), Assert.Single(calls));
            Assert.Same(selected, scene.Frame.Content);
            Assert.Same(buttons[0], Assert.Single(buttons, button => button.IsChecked == true));

            registry.SetHostedContributions([], []);
            await UnoVisualEvidence.WaitForAsync(() => menu.Children.Count == 3);
            var active = Assert.Single(menu.Children.Cast<DesktopShellNavigationItem>(), button => button.IsChecked == true);
            Assert.Same(list, active.Tag);
            Assert.Single(footer.Children);
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10, 4, 0)]
    [InlineData(DesktopVisualStyle.Fluent11, 3, 4)]
    [InlineData(DesktopVisualStyle.Paper, 0, 6)]
    public Task SelectedNavigationUsesItsOwnCompleteSurface(DesktopVisualStyle visual, double indicatorWidth, double radius)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            root.Resources.MergedDictionaries.Add(new DesktopShellResources());
            var item = new DesktopShellNavigationItem("放送日历", "\uE787")
            {
                Style = (Style)root.Resources["DesktopShellNavigationStyle"],
                Width = 190, HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top, IsChecked = true,
            };
            item.ApplyAppearance(visual, expanded: true, Application.Current.Resources);
            await DesktopTestPages.AttachAsync(root, item);
            root.UpdateLayout();

            Assert.Equal(indicatorWidth, item.SelectionIndicatorWidth);
            Assert.Equal(radius, item.CornerRadius.TopLeft);
            Assert.True(item.IsChecked);
            Assert.True(item.ActualHeight >= item.MinHeight);
            Assert.True(item.CaptionFits);
            Assert.Equal("放送日历", item.Caption);

            item.ApplyAppearance(visual, expanded: false, Application.Current.Resources);
            root.UpdateLayout();
            Assert.False(item.CaptionVisible);
            Assert.True(item.IsChecked);
        });

    [Fact]
    public Task LargerFontsIncreaseNavigationHeightInsteadOfClippingTheSelection()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            root.Resources.MergedDictionaries.Add(new DesktopShellResources());
            Application.Current.Resources["DesktopControlTextSize"] = 32d;
            var item = new DesktopShellNavigationItem("设置", "\uE713")
            {
                Style = (Style)root.Resources["DesktopShellNavigationStyle"], Width = 190,
                VerticalAlignment = VerticalAlignment.Top, IsChecked = true,
            };
            item.ApplyAppearance(DesktopVisualStyle.Paper, expanded: true, Application.Current.Resources);
            await DesktopTestPages.AttachAsync(root, item);
            root.UpdateLayout();
            Assert.True(double.IsNaN(item.Height));
            Assert.True(item.ActualHeight > 44);
            Assert.True(item.CaptionFits);
            Assert.Equal(0, item.SelectionIndicatorWidth);
        });
}
