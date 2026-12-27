using AniMeido.App.Services;
using AniMeido.Plugin.Base.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Reflection;
using Windows.System;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
[Trait("Category", "Mechanism")]
public sealed class DesktopFeedbackMotionTests
{
    [Theory]
    [InlineData("Fluent10", true)]
    [InlineData("Fluent11", true)]
    [InlineData("Paper", true)]
    [InlineData("Paper", false)]
    public Task LongDraftAndPreviewStartAtTheTopWhenSwitchingSteps(string style, bool enabled)
        => WithPageAsync(style, enabled, async (root, page, _, _) =>
        {
            var scroll = (ScrollViewer)page.Content;
            var editor = (StackPanel)page.FindName("Editor");
            var review = (StackPanel)page.FindName("ReviewPanel");
            var box = (TextBox)page.FindName("DescriptionBox");
            var heading = (TextBlock)page.FindName("ReviewHeading");
            var mouse = new DesktopTestMouse(root);
            Assert.Null(editor.RenderTransform);
            box.Text = string.Join("\n", Enumerable.Range(1, 48).Select(i => $"合成记录 {i}，切换步骤后能看到开头。"));
            var draft = box.Text;

            await ClickAtBottom("ReviewButton");
            Assert.Equal(Visibility.Visible, review.Visibility);
            Assert.Equal(0, scroll.VerticalOffset);
            await VerifyStep(review, heading, backward: false);
            await ClickAtBottom("EditButton");
            Assert.Equal(Visibility.Visible, editor.Visibility);
            Assert.Equal(0, scroll.VerticalOffset);
            Assert.Equal(draft, box.Text);
            await VerifyStep(editor, box, backward: true);

            async Task ClickAtBottom(string name)
            {
                root.UpdateLayout();
                await WaitForAsync(() => scroll.ScrollableHeight > 0);
                scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
                var button = (Button)page.FindName(name);
                await WaitForAsync(() => scroll.VerticalOffset > 0
                    && button.TransformToVisual(scroll).TransformPoint(default).Y + button.ActualHeight <= scroll.ViewportHeight);
                mouse.Click(button);
                root.UpdateLayout();
            }

            async Task VerifyStep(StackPanel active, FrameworkElement start, bool backward)
            {
                Assert.Null(scroll.RenderTransform);
                if (enabled)
                {
                    var transform = Assert.IsType<CompositeTransform>(active.RenderTransform);
                    Assert.True(style switch
                    {
                        "Fluent10" => transform.ScaleX < 1,
                        "Fluent11" => transform.TranslateY > 0,
                        _ => backward ? transform.TranslateX < 0 : transform.TranslateX > 0,
                    });
                    await WaitForAsync(() => active.RenderTransform == null);
                }
                Assert.Null(active.RenderTransform);
                Assert.Equal(1, active.Opacity);
                Assert.Equal(0, scroll.VerticalOffset);
                Assert.InRange(start.TransformToVisual(scroll).TransformPoint(default).Y, 0, scroll.ViewportHeight);
            }
        });

    [Theory]
    [InlineData("Fluent11", true)]
    [InlineData("Fluent10", true)]
    [InlineData("Paper", true)]
    [InlineData("Paper", false)]
    public Task RepeatingThePreviewClickCannotSubmitOrDismissTheDraft(string style, bool motion)
        => WithPageAsync(style, motion, async (root, page, reply, _) =>
        {
            var mouse = new DesktopTestMouse(root);
            var scroll = (ScrollViewer)page.Content;
            var preview = (Button)page.FindName("ReviewButton");
            var send = (Button)page.FindName("SendButton");
            var review = (StackPanel)page.FindName("ReviewPanel");
            ((TextBox)page.FindName("DescriptionBox")).Text = string.Join("\n", Enumerable.Repeat("测试反馈", 14));
            root.UpdateLayout();
            await WaitForAsync(() => scroll.ScrollableHeight > 0);
            scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
            root.UpdateLayout();
            var origin = preview.TransformToVisual(scroll).TransformPoint(default);
            var right = origin.X + preview.ActualWidth;
            var x = origin.X + preview.ActualWidth / 2;
            var y = origin.Y + preview.ActualHeight / 2;
            Assert.InRange(y, 1, scroll.ViewportHeight);
            mouse.Click(scroll, x, y);
            root.UpdateLayout();
            Assert.Equal(Visibility.Visible, review.Visibility);
            await WaitForAsync(() => send.IsLoaded && send.ActualWidth > 0);
            mouse.Click(scroll, x, y);
            Assert.Equal(0, reply.Calls);
            Assert.Equal(Visibility.Visible, review.Visibility);
            await WaitForAsync(() => review.RenderTransform == null);
            var target = send.TransformToVisual(scroll).TransformPoint(default);
            Assert.True(target.X >= right, $"预览在 {origin}，确认在 {target}");
            Assert.InRange(target.Y + send.ActualHeight / 2, 1, scroll.ViewportHeight);
            mouse.Click(send);
            Assert.Equal(1, reply.Calls);
            reply.Succeed();
            await page.PendingOperation;
        });

    [Fact]
    public Task KeyboardPreviewOfManyShortLinesShowsTheHeadingEvenOnTheFirstFrame()
        => WithPageAsync("Fluent10", true, async (root, page, _, _) =>
        {
            var scroll = (ScrollViewer)page.Content;
            var box = (TextBox)page.FindName("DescriptionBox");
            var preview = (Button)page.FindName("ReviewButton");
            var heading = (TextBlock)page.FindName("ReviewHeading");
            box.Text = string.Join("\n", Enumerable.Repeat("行", 1800));
            root.UpdateLayout();
            scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
            Assert.True(preview.Focus(FocusState.Keyboard));
            new DesktopTestMouse(root).Key(VirtualKey.Space);
            root.UpdateLayout();
            var review = (StackPanel)page.FindName("ReviewPanel");
            Assert.NotNull(review.RenderTransform);
            Assert.InRange(heading.TransformToVisual(scroll).TransformPoint(default).Y, 0, scroll.ViewportHeight - heading.ActualHeight);
            await WaitForAsync(() => review.RenderTransform == null);
            Assert.Equal(0, scroll.VerticalOffset);
            Assert.NotSame(preview, FocusManager.GetFocusedElement(root.XamlRoot!));
        });

    [Fact]
    public Task ValidationAndFailedSendStayPutWhileSuccessAndAnotherDraftTransitionOnce()
        => WithPageAsync("Fluent11", true, async (root, page, reply, setMotion) =>
        {
            var editor = (StackPanel)page.FindName("Editor");
            var review = (StackPanel)page.FindName("ReviewPanel");
            var success = (StackPanel)page.FindName("SuccessPanel");
            var box = (TextBox)page.FindName("DescriptionBox");
            var sender = (Button)page.FindName("SendButton");
            var back = (Button)page.FindName("EditButton");
            var preview = (Button)page.FindName("ReviewButton");
            var status = (InfoBar)page.FindName("Status");
            Click(preview);
            Assert.True(status.IsOpen);
            Assert.Null(editor.RenderTransform);
            box.Text = "本地合成草稿";
            Click(preview);
            Assert.NotNull(review.RenderTransform);
            Click(back);
            Assert.Null(review.RenderTransform);
            Assert.NotNull(editor.RenderTransform);
            Click(preview);
            Assert.Null(editor.RenderTransform);
            setMotion(false);
            Assert.Null(review.RenderTransform);
            setMotion(true);
            Click(sender);
            Assert.False(sender.IsEnabled || back.IsEnabled);
            reply.Next.SetException(new HttpRequestException("模拟失败"));
            await page.PendingOperation;
            Assert.True(sender.IsEnabled && back.IsEnabled && status.IsOpen);
            Assert.Null(review.RenderTransform);
            Assert.Equal("本地合成草稿", box.Text);
            Click(sender);
            reply.Succeed();
            await page.PendingOperation;
            root.UpdateLayout();
            Assert.Equal(Visibility.Visible, success.Visibility);
            Assert.NotNull(success.RenderTransform);
            Assert.Equal(2, reply.Calls);
            Assert.Equal(Reply.Receipt, ((TextBox)page.FindName("ReceiptBox")).Text);
            Click(Descendants(success).OfType<Button>().Single(b => b.Content as string == "写另一条反馈"));
            Assert.Null(success.RenderTransform);
            Assert.NotNull(editor.RenderTransform);
            Assert.Empty(box.Text);
            await DetachAsync(root, page);
            Assert.Null(editor.RenderTransform);
            Assert.Equal(1, editor.Opacity);
        });

    [Fact]
    public Task LateReceiptWhileAwayDoesNotAnimateOrTakeFocusOnReturn()
        => WithPageAsync("Paper", true, async (root, page, reply, _) =>
        {
            var review = (StackPanel)page.FindName("ReviewPanel");
            var success = (StackPanel)page.FindName("SuccessPanel");
            ((TextBox)page.FindName("DescriptionBox")).Text = "正在发送的合成反馈";
            Click((Button)page.FindName("ReviewButton"));
            Assert.NotNull(review.RenderTransform);
            Click((Button)page.FindName("SendButton"));
            await DetachAsync(root, page);
            Assert.Null(review.RenderTransform);
            var other = new Button { Content = "其他页面" };
            root.Children.Add(other);
            root.UpdateLayout();
            Assert.True(other.Focus(FocusState.Keyboard));
            reply.Succeed();
            await page.PendingOperation;
            Assert.Same(other, FocusManager.GetFocusedElement(root.XamlRoot!));
            Assert.Null(success.RenderTransform);
            root.Children.Remove(other);
            await AttachAsync(root, page);
            Assert.Equal(Visibility.Visible, success.Visibility);
            Assert.Null(success.RenderTransform);
        });

    private static void Click(Button button)
        => typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, null);

    private static Task WithPageAsync(string style, bool motion, Func<Grid, FeedbackSettingsPage, Reply, Action<bool>, Task> check)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = style });
            await using var theme = new ThemeService(store, null, () => motion);
            await theme.InitializeThemeAsync(root);
            using var reply = new Reply();
            using var http = new HttpClient(reply) { BaseAddress = new Uri("https://feedback.invalid") };
            var page = new FeedbackSettingsPage(http) { Width = 740, Height = 470 };
            try
            {
                await AttachAsync(root, page);
                root.UpdateLayout();
                await check(root, page, reply, on => { motion = on; theme.RefreshSystemMotionPreference(); });
            }
            finally
            {
                reply.Next.TrySetCanceled();
                await page.PendingOperation;
                await DetachAsync(root, page);
            }
        });

    private sealed class Reply : HttpMessageHandler
    {
        internal const string Receipt = "FB-0123456789abcdef0123456789abcdef";
        internal TaskCompletionSource<HttpResponseMessage> Next { get; private set; } = new();
        internal int Calls { get; private set; }
        internal void Succeed() => Next.SetResult(new HttpResponseMessage
        {
            Content = new StringContent($"{{\"receipt\":\"{Receipt}\"}}"),
        });

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            ++Calls;
            Next = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return Next.Task;
        }
    }
}
