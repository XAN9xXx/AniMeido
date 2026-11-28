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
            string dir = Path.GetDirectoryName(db.DatabasePath)!;
            string file = Path.Combine(dir, "connection");
            File.WriteAllBytes(file, WindowsUserProtection.Transform(System.Text.Encoding.ASCII.GetBytes(new string('A', 64)), true));
            var store = new SyncCredentialFile(file, b => WindowsUserProtection.Transform(b, true), b => WindowsUserProtection.Transform(b, false));
            var transport = new Receiver();
            using var dialog = new PersonalSyncDialog(root.XamlRoot!, db, null, dir, "测试设备", store, transport);
            var shown = dialog.ShowAsync();
            try
            {
                var body = (StackPanel)((ScrollViewer)((StackPanel)dialog.Content).Children.Last()).Content;
                Button Button(string text) => body.Children.OfType<Button>().Single(b => Equals(b.Content, text));
                async Task Click(string label) { Invoke(Button(label)); await dialog.PendingAction; }
                Assert.Empty(transport.Methods);
                await Click("预览标记和评分");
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
            }
            finally { dialog.Hide(); await shown; }
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task RecoveryRequiresAnExplicitConfirmation(bool alreadyPaired)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var db = fixture.Factory;
            string dir = Path.GetDirectoryName(db.DatabasePath)!;
            string file = Path.Combine(dir, "connection");
            if (alreadyPaired)
                File.WriteAllBytes(file, WindowsUserProtection.Transform(System.Text.Encoding.ASCII.GetBytes(new string('A', 64)), true));
            var store = new SyncCredentialFile(file, b => WindowsUserProtection.Transform(b, true), b => WindowsUserProtection.Transform(b, false));
            var transport = new Receiver();
            using var dialog = new PersonalSyncDialog(root.XamlRoot!, db, null, dir, "测试设备", store, transport);
            var shown = dialog.ShowAsync();
            try
            {
                var body = (StackPanel)((ScrollViewer)((StackPanel)dialog.Content).Children.Last()).Content;
                async Task Click(string label)
                {
                    Invoke(body.Children.OfType<Button>().Single(b => Equals(b.Content, label)));
                    await dialog.PendingAction;
                }
                async Task Prepare()
                {
                    await Click(alreadyPaired ? "设置恢复码" : "用恢复码找回");
                    if (!alreadyPaired)
                    {
                        Assert.Single(body.Children.OfType<PasswordBox>()).Password = DevicePairing.NewRecoveryCode();
                        await Click("继续");
                    }
                }
                await Prepare();
                await Click("取消");
                Assert.Empty(transport.Methods);
                await Prepare();
                await Click(alreadyPaired ? "已保存，启用恢复码" : "找回并撤销旧设备");
                Assert.Equal(["POST"], transport.Methods);
                Assert.False(dialog.Applied);
                Assert.Contains(((StackPanel)dialog.Content).Children.OfType<TextBlock>(), block =>
                    block.Text.StartsWith(alreadyPaired ? "恢复码已启用" : "已找回", StringComparison.Ordinal));
            }
            finally { dialog.Hide(); await shown; }
        });
    private sealed class Receiver : HttpMessageHandler
    {
        public List<string> Methods { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Methods.Add(request.Method.Method);
            var works = Enumerable.Range(1, 9).ToDictionary(i => i, _ => new SyncWork(null, 8.5));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = JsonContent.Create(new { space = new string('1',32), revision=1, works }) });
        }
    }
}
