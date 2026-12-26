using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Shared;
using Microsoft.UI.Xaml.Controls;
using System.Net;
using System.Net.Http.Json;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public class PersonalSyncDialogTests
{
    [Fact]
    public Task ConflictSelectionSurvivesPagingAndOnlyConfirmWrites()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var db = fixture.Factory;
            var scores = new ArchiveService(db);
            await scores.SetPersonalRatingAsync(1, "测试作品", 6.5);
            await scores.SetPersonalRatingAsync(-1, "未匹配的旧作品", 7);
            string dir = Path.GetDirectoryName(db.DatabasePath)!;
            string file = Path.Combine(dir, "cloud-v1", "connection");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, WindowsUserProtection.Transform(System.Text.Encoding.ASCII.GetBytes(new string('A', 64)), true));
            var transport = new Receiver();
            using var dialog = new PersonalSyncDialog(root.XamlRoot!, db, null, dir, "测试设备", SyncDestination.Cloud,
                b => WindowsUserProtection.Transform(b, true), b => WindowsUserProtection.Transform(b, false), transport);
            var shown = dialog.ShowAsync();
            try
            {
                var body = (StackPanel)((ScrollViewer)((StackPanel)dialog.Content).Children.Last()).Content;
                Button Button(string text) => body.Children.OfType<Button>().Single(b => Equals(b.Content, text));
                async Task Click(string label) { Invoke(Button(label)); await dialog.PendingAction; }
                Assert.Empty(transport.Methods);
                await Click("预览同步内容");
                var message = ((StackPanel)dialog.Content).Children.OfType<TextBlock>().Single();
                Assert.Contains("1 部旧作品", message.Text);
                Assert.Contains(body.Children.OfType<TextBlock>(), t => t.Text.Contains("上传全部") && t.Text.Contains("偏好"));
                Assert.Contains(body.Children.OfType<TextBlock>(), t => t.Text.Contains("看完通常代表喜欢"));
                Assert.Contains(body.Children.OfType<TextBlock>(), t => t.Text.Contains("无感"));
                Assert.DoesNotContain(body.Children.OfType<TextBlock>(), t => t.Text == "作品 0");
                Assert.DoesNotContain(body.Children.OfType<TextBlock>(), t => t.Text == "作品 -1");
                Assert.False(Button("确认同步").IsEnabled);
                var choice = Assert.Single(body.Children.OfType<ComboBox>());
                choice.SelectedIndex = 1;
                await Click("下一页");
                await Click("上一页");
                Assert.Equal(1, Assert.Single(body.Children.OfType<ComboBox>()).SelectedIndex);
                Assert.Equal(["GET"], transport.Methods);
                await Click("确认同步");
                Assert.True(dialog.Applied);
                Assert.Equal(["GET", "POST"], transport.Methods);
                Assert.Equal(8.5, (await scores.GetArchiveAsync(1))!.PersonalRating);
                Assert.Equal(7, (await scores.GetArchiveAsync(-1))!.PersonalRating);
                var profile = await new PreferenceService(db).ReadAsync();
                Assert.Equal(CompletionHabit.UsuallyLike, profile.Habits.Completion);
                Assert.Equal(WorkAttitude.Neutral, profile.Works[1].Attitude);
                await Click("预览同步内容");
                Assert.Contains("1 部旧作品", message.Text);
                Assert.Contains(body.Children.OfType<TextBlock>(), t => t.Text.Contains("上传全部") && t.Text.Contains("偏好"));
                Assert.True(Button("确认一致").IsEnabled);
            }
            finally { dialog.Hide(); await shown; }
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ConnectNewDeviceShowsOneCodeAndKeepsExistingIdentity(bool alreadyPaired)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var db = fixture.Factory;
            string dir = Path.GetDirectoryName(db.DatabasePath)!;
            string file = Path.Combine(dir, "cloud-v1", "connection");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var usbFile = Path.Combine(dir, "connection");
            var oldCipher = WindowsUserProtection.Transform(System.Text.Encoding.ASCII.GetBytes(new string('C', 64)), true);
            File.WriteAllBytes(usbFile, oldCipher);
            if (alreadyPaired)
                File.WriteAllBytes(file, WindowsUserProtection.Transform(System.Text.Encoding.ASCII.GetBytes(new string('A', 64)), true));
            var transport = new Receiver();
            using var dialog = new PersonalSyncDialog(root.XamlRoot!, db, null, dir, "测试设备", SyncDestination.Cloud,
                b => WindowsUserProtection.Transform(b, true), b => WindowsUserProtection.Transform(b, false), transport);
            var shown = dialog.ShowAsync();
            try
            {
                var body = (StackPanel)((ScrollViewer)((StackPanel)dialog.Content).Children.Last()).Content;
                async Task Click(string label)
                {
                    Invoke(body.Children.OfType<Button>().Single(b => Equals(b.Content, label)));
                    await dialog.PendingAction;
                }
                Assert.Empty(transport.Methods);
                Assert.Contains(body.Children.OfType<TextBlock>(), t => t.Text.Contains("同步服务") && t.Text.Contains("偏好"));
                await Click("连接新设备");
                Assert.Contains(body.Children.OfType<TextBlock>(), t => t.Text == "001 234");
                Assert.Equal(alreadyPaired ? ["/invites"] : new[] { "/spaces", "/invites" }, transport.Paths);
                Assert.All(transport.Requests, uri => Assert.Equal(
                    "https://api.animeido.com:38443/personal-sync/v1/" + uri.Segments.Last(), uri.AbsoluteUri));
                Assert.True(File.Exists(file));
                Assert.Equal(oldCipher, File.ReadAllBytes(usbFile));
                Assert.False(dialog.Applied);
            }
            finally { dialog.Hide(); await shown; }
        });
    [Theory]
    [InlineData(false, null, false)]
    [InlineData(false, "1", false)]
    [InlineData(true, null, false)]
    [InlineData(true, "https://another.example", false)]
    [InlineData(true, "1", true)]
    public void OnlyExplicitIsolatedWindowsRunsUseUsbCredentials(bool isolated, string? optIn, bool usb)
    {
        var target = SyncDestination.ForWindows(isolated, optIn);
        Assert.Equal(usb ? "http://127.0.0.1:18768/" : "https://api.animeido.com:38443/personal-sync/v1/", target.Address.AbsoluteUri);
        Assert.Equal(usb ? "device-sync" : Path.Combine("device-sync", "cloud-v1"), target.DirectoryFor("device-sync"));
    }

    [Theory]
    [InlineData("/spaces", HttpStatusCode.TooManyRequests, "请求过多")]
    [InlineData("/spaces", HttpStatusCode.ServiceUnavailable, "服务暂时不可用")]
    [InlineData("/join", HttpStatusCode.TooManyRequests, "请求过多")]
    [InlineData("/join", HttpStatusCode.Conflict, "设备数已满")]
    [InlineData("/invites", HttpStatusCode.Conflict, "设备数已满")]
    public Task ServerRefusalsShowActionableFeedbackWithoutRetry(string route, HttpStatusCode code, string expected)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var db = fixture.Factory;
            var dir = Path.GetDirectoryName(db.DatabasePath)!;
            var file = Path.Combine(dir, "cloud-v1", "connection");
            if (route == "/invites")
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file, System.Text.Encoding.ASCII.GetBytes(new string('A', 64)));
            }
            var transport = new Receiver { Failure = code };
            using var dialog = new PersonalSyncDialog(root.XamlRoot!, db, null, dir, "测试", SyncDestination.Cloud,
                b => b, b => b, transport);
            var shown = dialog.ShowAsync();
            try
            {
                var outer = (StackPanel)dialog.Content;
                var body = (StackPanel)((ScrollViewer)outer.Children.Last()).Content;
                async Task Click(string label)
                {
                    Invoke(body.Children.OfType<Button>().Single(b => Equals(b.Content, label)));
                    await dialog.PendingAction;
                }
                if (route == "/join")
                {
                    await Click("输入配对码");
                    body.Children.OfType<TextBox>().Single().Text = "123456";
                    await Click("连接");
                }
                else await Click("连接新设备");
                Assert.Equal(route, Assert.Single(transport.Paths));
                Assert.Contains(expected, outer.Children.OfType<TextBlock>().Single().Text);
                Assert.Equal(route == "/invites", File.Exists(file));
            }
            finally { dialog.Hide(); await shown; }
        });

    private sealed class Receiver : HttpMessageHandler
    {
        public HttpStatusCode? Failure { get; init; }
        public List<string> Methods { get; } = [];
        public List<Uri> Requests { get; } = [];
        public List<string> Paths { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Methods.Add(request.Method.Method);
            Assert.NotEqual(new string('C', 64), request.Headers.Authorization?.Parameter);
            Requests.Add(request.RequestUri!);
            Paths.Add("/" + request.RequestUri!.Segments.Last());
            if (Failure is {} code) return Task.FromResult(new HttpResponseMessage(code));
            if (Paths.Last() is "/spaces" or "/invites")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = Paths.Last() == "/spaces"
                    ? JsonContent.Create(new { token = new string('B', 64) }) : JsonContent.Create(new { code = "001234" }) });
            var works = Enumerable.Range(1, 9).ToDictionary(i => i, _ => new SyncWork(null, 8.5));
            var profile = new PreferenceSnapshot(new(CompletionHabit.UsuallyLike),
                new Dictionary<int, WorkPreference> { [1] = new(WorkAttitude.Neutral) });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = JsonContent.Create(new { space = new string('1',32), revision = 1, protocol = 2, works, profile }) });
        }
    }
}
