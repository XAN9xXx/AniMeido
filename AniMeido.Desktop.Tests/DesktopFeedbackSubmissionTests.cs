using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using AniMeido.Plugin.Base;
using AniMeido.Plugin.Base.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopFeedbackSubmissionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PreviewAndRetrySendExactlyTheSelectedDraft(bool attachments)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var route = Assert.Single(new BasePlugin().GetNavigationItems(), r => r.PageType == typeof(FeedbackSettingsPage));
            Assert.True(route.IsSettingsPage);
            await using var fixture = await Fixture.CreateAsync();
            var directory = Path.GetDirectoryName(fixture.DatabasePath)!;
            var path = Path.Combine(directory, "samples.log.1");
            await File.WriteAllTextAsync(path, "合成日志正文", System.Text.Encoding.Unicode);
            var png = Path.Combine(directory, "截图.gif");
            await File.WriteAllBytesAsync(png, Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw=="));
            var port = Environment.GetEnvironmentVariable("ANIMEIDO_TEST_FEEDBACK_PORT");
            using var handler = new LostReplyHandler(port is not null);
            using var http = new HttpClient(handler) { BaseAddress = new Uri($"http://127.0.0.1:{port ?? "18764"}") };
            var page = new FeedbackSettingsPage(http)
            {
                ShowPickerAsync = picker =>
                {
                    bool log = picker.FileTypeFilter.Contains("*");
                    Assert.Equal(log ? new[] { "*" } : [".png", ".jpg", ".jpeg", ".jfif", ".webp", ".gif", ".bmp", ".tif", ".tiff"], picker.FileTypeFilter.ToArray());
                    return Task.FromResult<string?>(log ? path : png);
                }
            };
            await AttachAsync(root, page);
            Button Button(string name) => (Button)page.FindName(name);
            var description = (TextBox)page.FindName("DescriptionBox");
            ((ComboBox)page.FindName("CategoryBox")).SelectedIndex = attachments ? 0 : 1;
            description.Text = "本地验收：合成反馈";
            Invoke(Button("AddLog"));
            await page.PendingOperation;
            if (attachments)
            {
                Invoke(Button("AddImage"));
                await page.PendingOperation;
                await File.WriteAllTextAsync(path, "选择完成后文件发生变化");
            }
            else Invoke(Button("RemoveLog"));

            Invoke(Button("ReviewButton"));
            Assert.Empty(handler.Requests);
            Assert.Equal(Visibility.Visible, ((StackPanel)page.FindName("ReviewPanel")).Visibility);
            if (attachments) Assert.Equal("合成日志正文", ((TextBox)page.FindName("LogPreview")).Text);
            Invoke(Button("SendButton"));
            Assert.False(Button("SendButton").IsEnabled);
            handler.Release.SetResult();
            await page.PendingOperation;
            Assert.Equal("本地验收：合成反馈", description.Text);
            Assert.True(Button("SendButton").IsEnabled);
            Invoke(Button("SendButton"));
            await page.PendingOperation;
            Assert.True(Button("SendButton").IsEnabled);
            Invoke(Button("SendButton"));
            await page.PendingOperation;
            Assert.Equal(3, handler.Requests.Count);
            Assert.Single(handler.Requests.Distinct());
            using var json = JsonDocument.Parse(handler.Requests[0]);
            Assert.Equal(attachments ? "problem" : "idea", json.RootElement.GetProperty("category").GetString());
            var files = json.RootElement.GetProperty("attachments");
            Assert.Equal(attachments ? 2 : 0, files.GetArrayLength());
            if (attachments)
            {
                var log = Assert.Single(files.EnumerateArray(), f => f.GetProperty("name").GetString() == "samples.log.1");
                Assert.Equal("合成日志正文", System.Text.Encoding.Unicode.GetString(log.GetProperty("data").GetBytesFromBase64()).TrimStart('\uFEFF'));
                Assert.DoesNotContain(directory, log.GetProperty("name").GetString()!);
            }
            Assert.Equal(handler.Receipt, ((TextBox)page.FindName("ReceiptBox")).Text);
            Assert.Equal(Visibility.Collapsed, ((StackPanel)page.FindName("ReviewPanel")).Visibility);
            await DetachAsync(root, page);
        });

    [Fact]
    public Task DialogFailureLeavesBothAttachmentButtonsAvailable()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var page = new FeedbackSettingsPage { ShowPickerAsync = _ => throw new ArgumentNullException("key") };
            await AttachAsync(root, page);
            var add = (Button)page.FindName("AddImage");
            Invoke(add);
            await page.PendingOperation;
            var status = (InfoBar)page.FindName("Status");
            Assert.True(status.IsOpen);
            Assert.Contains("文件选择窗口", status.Message);
            Assert.True(add.IsEnabled && ((Button)page.FindName("AddLog")).IsEnabled);
            await DetachAsync(root, page);
        });

    // 常规测试无需独立服务。本机联调时转发到真实收件箱，再模拟回执丢失。
    private sealed class LostReplyHandler(bool forward) : DelegatingHandler(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal List<string> Requests { get; } = [];
        internal string Receipt { get; private set; } = "FB-0123456789abcdef0123456789abcdef";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests.Add(await request.Content!.ReadAsStringAsync(token));
            await Release.Task;
            if (Requests.Count == 1)
            {
                // 保留一个没有监听的回环端口，让第一次提交经历真实的连接失败。
                using var offline = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                offline.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                request.RequestUri = new Uri($"http://{offline.LocalEndPoint}/v1/feedback");
                return await base.SendAsync(request, token);
            }
            var response = forward ? await base.SendAsync(request, token) : new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(JsonSerializer.Serialize(new { receipt = Receipt })) };
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            var receipt = json.RootElement.GetProperty("receipt").GetString()!;
            if (Requests.Count == 2) { Receipt = receipt; response.Dispose(); throw new HttpRequestException("回执丢失"); }
            Assert.Equal(Receipt, receipt);
            return response;
        }
    }
}
