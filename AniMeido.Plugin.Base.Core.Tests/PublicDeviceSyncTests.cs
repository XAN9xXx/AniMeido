using System.Net;
using AniMeido.Contracts.Models;
using AniMeido.Mobile;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class PublicDeviceSyncFactAttribute : FactAttribute
{
    public PublicDeviceSyncFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("ANIMEIDO_TEST_PUBLIC_SYNC") != "1")
            Skip = "仅在明确允许写入公网合成数据时设置 ANIMEIDO_TEST_PUBLIC_SYNC=1";
    }
}

public class PublicDeviceSyncTests
{
    [PublicDeviceSyncFact]
    public async Task PairedPrivateLibraries_SyncBothWays_ResolveConflict_AndRejectRevokedDevice()
    {
        const int work = 39;
        using var phonePaths = new MockAppDataPaths();
        using var desktopPaths = new MockAppDataPaths();
        using var phoneHttp = Client();
        using var desktopHttp = Client();
        var phone = await MobileLibrary.OpenAsync(phonePaths);
        var desktop = await MobileLibrary.OpenAsync(desktopPaths);
        var a = Pairing(phoneHttp, phonePaths);
        var b = Pairing(desktopHttp, desktopPaths);
        try
        {
            await a.CreateAsync("合成验收手机");
            await b.JoinAsync(await a.InviteAsync(), "合成验收电脑");
            var members = await a.DevicesAsync();
            Assert.Equal(2, members.Length);
            var other = Assert.Single(members, m => !m.Current);
            var aHistory = a.HistoryDirectory(phonePaths.RootDirectory);
            var bHistory = b.HistoryDirectory(desktopPaths.RootDirectory);

            await phone.Tracking.SetStatusAsync(work, AnimeTrackingStatus.Watching);
            await phone.Archive.SetPersonalRatingAsync(work, "合成作品", 8.5);
            await Sync(phoneHttp, phone.Database, aHistory);
            await Sync(desktopHttp, desktop.Database, bHistory);
            Assert.Equal(new SyncWork((int)AnimeTrackingStatus.Watching, 8.5), (await DeviceSync.ReadAsync(desktop.Database))[work]);

            await desktop.Tracking.SetStatusAsync(work, AnimeTrackingStatus.Completed);
            await desktop.Archive.SetPersonalRatingAsync(work, "合成作品", 9.5);
            await Sync(desktopHttp, desktop.Database, bHistory);
            await phone.Archive.SetPersonalRatingAsync(work, "合成作品", 6.5);
            var preview = await DeviceSyncClient.PreviewAsync(phoneHttp, phone.Database, aHistory);
            var conflict = Assert.Single(preview.Rows, r => r.Conflict);
            Assert.Equal((work, SyncField.Rating, (double?)6.5, (double?)9.5), (conflict.AnimeId, conflict.Field, conflict.Local, conflict.Remote));
            Assert.Equal(new SyncWork((int)AnimeTrackingStatus.Watching, 6.5), (await DeviceSync.ReadAsync(phone.Database))[work]);
            await DeviceSyncClient.ConfirmAsync(phoneHttp, phone.Database, preview, new() { [(work, SyncField.Rating)] = true });
            Assert.Equal(new SyncWork((int)AnimeTrackingStatus.Completed, 9.5), (await DeviceSync.ReadAsync(phone.Database))[work]);

            await a.RevokeAsync(other.Id);
            var rejected = await Assert.ThrowsAsync<HttpRequestException>(() => DeviceSyncClient.PreviewAsync(desktopHttp, desktop.Database, bHistory));
            Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
            Assert.True(Assert.Single(await a.DevicesAsync()).Current);
        }
        finally
        {
            try { if (b.Connected) await b.DisconnectAsync(); }
            finally { if (a.Connected) await a.DisconnectAsync(); }
        }
    }

    private static HttpClient Client() => new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        BaseAddress = new Uri("https://api.animeido.com:38443/personal-sync/v1/"),
        Timeout = TimeSpan.FromSeconds(20),
    };

    // 测试不跨进程重开，临时文件仅记录占位符，不把公网凭证落盘。
    private static DevicePairing Pairing(HttpClient http, MockAppDataPaths paths) => new(http,
        new SyncCredentialFile(Path.Combine(paths.RootDirectory, "test-device"), _ => [], _ => throw new InvalidOperationException()));

    private static async Task Sync(HttpClient http, SqliteConnectionFactory db, string history)
    {
        var preview = await DeviceSyncClient.PreviewAsync(http, db, history);
        Assert.DoesNotContain(preview.Rows, r => r.Conflict);
        await DeviceSyncClient.ConfirmAsync(http, db, preview, new());
    }
}
