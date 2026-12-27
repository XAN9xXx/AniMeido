using AniMeido.App.Services;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopCardSelectionTests
{
    [Theory]
    [InlineData(DesktopVisualStyle.Fluent11, true)]
    [InlineData(DesktopVisualStyle.Fluent10, true)]
    [InlineData(DesktopVisualStyle.Paper, true)]
    [InlineData(DesktopVisualStyle.Fluent11, false)]
    [InlineData(DesktopVisualStyle.Fluent10, false)]
    [InlineData(DesktopVisualStyle.Paper, false)]
    public Task SelectedCardsAreMarkedAboveTheContentAfterThePointerLeaves(DesktopVisualStyle style, bool screenshots)
        => DesktopInteractionRenderTests.WithThemeAsync(style, screenshots, async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            Page page;
            if (screenshots)
            {
                var start = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
                await new ArchiveService(fixture.Factory).ImportScreenshotsAsync(Enumerable.Range(0, 4)
                    .Select(i => new AnimeScreenshot($"shot{i}", Path.Combine(fixture.BackupDirectory, $"{i}.png"),
                        "test", start.AddMinutes(-i), "合成窗口", "test", 800, 450, null, null, null, null, "", false)).ToArray());
                var archive = fixture.Archives(new Source());
                await archive.OnNavigatedToAsync("shot0");
                page = archive;
            }
            else
            {
                var tracking = new TrackingService(fixture.Factory);
                for (int i = 1; i <= 4; i++) await tracking.SetStatusAsync(i, AnimeTrackingStatus.Watching);
                page = fixture.Mine(new Source());
            }
            page.Width = 1060;
            page.Height = 730;
            try
            {
                await AttachAsync(root, page);
                if (page is ArchivePage archive)
                {
                    await archive.PendingActivation;
                    await archive.PendingRead;
                    await WaitForArchiveInputAsync(archive);
                }
                else await ((ManagementPage)page).PendingActivation;
                var mouse = new DesktopTestMouse(root);
                var list = (ListViewBase)page.FindName(screenshots ? "ScreenshotList" : "MineList");
                root.UpdateLayout();
                if (page is ManagementPage mine) mine.SetBatchMode(true);
                else Invoke((Button)page.FindName("ScreenshotBatchButton"));
                root.UpdateLayout();
                Assert.Equal(ListViewSelectionMode.Multiple, list.SelectionMode);
                await WaitForAsync(() => list.Opacity == 1 && list.ContainerFromIndex(2) is SelectorItem { ActualWidth: > 0 }
                    && page.FindName("SectionBody") is Grid { IsHitTestVisible: true, RenderTransform: null });
                list.SelectedItems.Clear();
                SelectorItem Card(int i) => (SelectorItem)list.ContainerFromIndex(i);
                mouse.Click(Card(0));
                mouse.Click(Card(2));
                mouse.MoveTo(root, 0, 0);
                Assert.Equal(2, list.SelectedItems.Count);
                await CheckAsync(0, true);
                await CheckAsync(1, false);
                await CheckAsync(2, true);
                mouse.Click(Card(0), 14, 14);
                mouse.MoveTo(root, 0, 0);
                Assert.Single(list.SelectedItems);
                await CheckAsync(0, false);
                await CheckAsync(2, true);

                async Task CheckAsync(int index, bool selected)
                {
                    root.UpdateLayout();
                    var card = Card(index);
                    Assert.Equal(selected, card.IsSelected);
                    var accent = ((SolidColorBrush)Application.Current.Resources["DesktopAccentBrush"]).Color;
                    var bitmap = new RenderTargetBitmap();
                    await bitmap.RenderAsync(card);
                    var pixels = (await bitmap.GetPixelsAsync()).ToArray();
                    int width = bitmap.PixelWidth;
                    bool AccentAt(int x, int y)
                    {
                        int i = (y * width + x) * 4;
                        return pixels[i + 3] > 245 && Math.Abs(pixels[i] - accent.B) + Math.Abs(pixels[i + 1] - accent.G)
                            + Math.Abs(pixels[i + 2] - accent.R) < 12;
                    }
                    // 看实际像素，而非被卡片遮在后面的选中态或焦点框。
                    int top = Enumerable.Range(width / 4, width / 2).Count(x => AccentAt(x, 0) || AccentAt(x, 1));
                    int badge = Enumerable.Range(4, 24).Sum(y => Enumerable.Range(4, 24).Count(x => AccentAt(x, y)));
                    Assert.True(selected ? top > width / 3 && badge > 135 : top < width / 8 && badge < 30,
                        $"{style} {list.Name}[{index}] 选中={selected}，顶边 {top}/{width}，角标 {badge}");
                }
            }
            finally { await DetachAsync(root, page); }
        });
}
