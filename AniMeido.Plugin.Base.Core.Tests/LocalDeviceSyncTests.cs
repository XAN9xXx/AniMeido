using System.Net.Http.Headers;
using System.Net.Http.Json;
using AniMeido.Contracts.Models;
using AniMeido.Mobile;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class LocalDeviceSyncFactAttribute : FactAttribute
{
    public LocalDeviceSyncFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("ANIMEIDO_TEST_SYNC_PORT") is null)
            Skip = "由 Tools/PersonalSync/test_local.py 使用隔离服务运行";
    }
}

public class LocalDeviceSyncTests
{
    [LocalDeviceSyncFact]
    public async Task Preferences_ConvergeWithoutMarks_PreserveLocalOnlyWorksAndRespectManualConflicts()
    {
        int port = int.Parse(Environment.GetEnvironmentVariable("ANIMEIDO_TEST_SYNC_PORT")!);
        HttpClient Client() => new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
            { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        using var a = Client();
        using var b = Client();
        using var phone = new MockAppDataPaths();
        using var desktop = new MockAppDataPaths();
        var pdb = (await MobileLibrary.OpenAsync(phone)).Database;
        var ddb = (await MobileLibrary.OpenAsync(desktop)).Database;
        var ph = Path.Combine(phone.RootDirectory, "sync");
        var dh = Path.Combine(desktop.RootDirectory, "sync");
        var p = new PreferenceService(pdb);
        var d = new PreferenceService(ddb);
        a.DefaultRequestHeaders.Authorization = new("Bearer", await Post(a, "/spaces", new {}, "token"));
        var code = await Post(a, "/invites", new {}, "code");
        b.DefaultRequestHeaders.Authorization = new("Bearer", await Post(b, "/join", new {code}, "token"));

        var habits = new PreferenceHabits(CompletionHabit.UsuallyLike, 7.5, 5);
        await p.SetHabitsAsync(habits);
        await p.SetWorkAsync(39, new(WorkAttitude.Neutral));
        await p.SetWorkAsync(-39, new(WorkAttitude.Like));
        await d.SetWorkAsync(39, new(ExcludeFromLearning: true));
        var first = await DeviceSyncClient.PreviewAsync(a, pdb, ph);
        Assert.Equal(1, first.LocalOnlyCount);
        Assert.Equal(4, first.Rows.Count);
        Assert.DoesNotContain(first.Rows, r => r.AnimeId < 0);
        await DeviceSyncClient.ConfirmAsync(a, pdb, first, new());
        var incoming = await DeviceSyncClient.PreviewAsync(b, ddb, dh);
        Assert.DoesNotContain(incoming.Rows, r => r.Conflict);
        Assert.Equal(0d, Assert.Single(incoming.Rows, r => r.Field == SyncField.Attitude).Proposed);
        Assert.Equal(default, (await d.ReadAsync()).Habits);
        await DeviceSyncClient.ConfirmAsync(b, ddb, incoming, new());
        await Sync(a, pdb, ph);
        Assert.Equal(habits, (await d.ReadAsync()).Habits);
        Assert.Equal(new WorkPreference(WorkAttitude.Neutral, true), (await p.ReadAsync()).Works[39]);
        Assert.False((await d.ReadAsync()).Works.ContainsKey(-39));
        Assert.Null(await new ArchiveService(ddb).GetArchiveAsync(39));

        await p.SetWorkAsync(39, new(WorkAttitude.Like, true));
        await d.SetWorkAsync(39, new(WorkAttitude.Dislike));
        await p.SetHabitsAsync(habits with { LikeFrom = 6 });
        await d.SetHabitsAsync(habits with { DislikeThrough = 7 });
        await Sync(a, pdb, ph);
        var conflicts = await DeviceSyncClient.PreviewAsync(b, ddb, dh);
        Assert.Equal(3, conflicts.Rows.Count(r => r.Conflict));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DeviceSyncClient.ConfirmAsync(b, ddb, conflicts, new()));
        var decisions = conflicts.Rows.Where(r => r.Conflict)
            .ToDictionary(r => (r.AnimeId, r.Field), r => r.Field == SyncField.LikeFrom);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DeviceSyncClient.ConfirmAsync(b, ddb, conflicts, decisions));
        decisions[(0, SyncField.DislikeThrough)] = true;
        await DeviceSyncClient.ConfirmAsync(b, ddb, conflicts, decisions);
        await Sync(a, pdb, ph);
        var merged = await p.ReadAsync();
        Assert.Equal(new WorkPreference(WorkAttitude.Dislike), merged.Works[39]);
        Assert.Equal(habits with { LikeFrom = 6 }, merged.Habits);

        await d.SetWorkAsync(39, default);
        await d.SetHabitsAsync(default);
        var stale = await DeviceSyncClient.PreviewAsync(a, pdb, ph);
        await Sync(b, ddb, dh);
        await Assert.ThrowsAsync<InvalidOperationException>(() => DeviceSyncClient.ConfirmAsync(a, pdb, stale, new()));
        await Sync(a, pdb, ph);
        var cleared = await p.ReadAsync();
        Assert.Equal(default, cleared.Habits);
        Assert.Equal(-39, Assert.Single(cleared.Works).Key);
        Assert.Empty((await DeviceSyncClient.PreviewAsync(b, ddb, dh)).Rows);
    }

    [LocalDeviceSyncFact]
    public async Task TwoPrivateLibraries_ConfirmOverHttp_ThenClearOneFieldAndResolveScoreConflict()
    {
        int port = int.Parse(Environment.GetEnvironmentVariable("ANIMEIDO_TEST_SYNC_PORT")!);
        using var a = Client();
        using var b = Client();
        using var phone = new MockAppDataPaths();
        using var desktop = new MockAppDataPaths();
        var p = await MobileLibrary.OpenAsync(phone);
        var d = await MobileLibrary.OpenAsync(desktop);
        var pdb = new SqliteConnectionFactory(phone);
        var ddb = new SqliteConnectionFactory(desktop);
        var key = await Post(a, "/spaces", new {}, "token");
        a.DefaultRequestHeaders.Authorization = new("Bearer", key);
        var code = await Post(a, "/invites", new {}, "code");
        b.DefaultRequestHeaders.Authorization = new("Bearer", await Post(b, "/join", new {code}, "token"));

        await p.Tracking.SetStatusAsync(39, AnimeTrackingStatus.Watching);
        // 旧库中保留的本机条目不能阻止其他作品同步，也不能并入编号相反的作品。
        await p.Tracking.SetStatusAsync(-39, AnimeTrackingStatus.Completed);
        await p.Archive.UpsertArchiveAsync(-39, "旧条目", 6.5, "只保存在手机");
        await d.Archive.UpsertArchiveAsync(39, "合成作品", 8.5, "不上传的笔记");
        var ph = Path.Combine(phone.RootDirectory, "sync");
        var dh = Path.Combine(desktop.RootDirectory, "sync");
        var aBase = await Sync(a, pdb, ph);
        var bBase = await Sync(b, ddb, dh);
        aBase = await Sync(a, pdb, ph);
        Assert.Equal(bBase[39], aBase[39]);
        Assert.Equal(new SyncWork(1, 8.5), aBase[39]);

        await p.Tracking.RemoveStatusAsync(39);
        await p.Archive.SetPersonalRatingAsync(39, "合成作品", 9.5);
        await d.Archive.SetPersonalRatingAsync(39, "合成作品", 7);
        var stale = await DeviceSyncClient.PreviewAsync(b, ddb, dh);
        aBase = await Sync(a, pdb, ph);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DeviceSyncClient.ConfirmAsync(b, ddb, stale, new()));
        var preview = await DeviceSyncClient.PreviewAsync(b, ddb, dh);
        var conflict = Assert.Single(preview.Rows, r => r.Conflict);
        Assert.Equal(SyncField.Rating, conflict.Field);
        bBase = await DeviceSyncClient.ConfirmAsync(b, ddb, preview, new() {[(39, SyncField.Rating)] = false});
        await Sync(a, pdb, ph);
        Assert.Equal(new SyncWork(null, 7), (await DeviceSync.ReadAsync(pdb))[39]);
        Assert.Equal(AnimeTrackingStatus.Completed, await p.Tracking.GetStatusAsync(-39));
        Assert.Equal(6.5, (await p.Archive.GetArchiveAsync(-39))!.PersonalRating);
        Assert.Null(await d.Archive.GetArchiveAsync(-39));
        Assert.Equal("不上传的笔记", (await d.Archive.GetArchiveAsync(39))!.SummaryNote);

        HttpClient Client() => new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
            { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
    }

    [LocalDeviceSyncFact]
    public async Task ReplacementPhone_JoinsWithoutOverwritingItsShelf_RevokedPreviewCannotPublish()
    {
        int port = int.Parse(Environment.GetEnvironmentVariable("ANIMEIDO_TEST_SYNC_PORT")!);
        HttpClient Client() => new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
            { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        using var desktop = Client();
        using var oldPhone = Client();
        using var replacement = Client();
        using var oldPaths = new MockAppDataPaths();
        using var newPaths = new MockAppDataPaths();
        var oldLibrary = await MobileLibrary.OpenAsync(oldPaths);
        var newLibrary = await MobileLibrary.OpenAsync(newPaths);
        var oldDb = oldLibrary.Database;
        var newDb = newLibrary.Database;
        var oldHistory = Path.Combine(oldPaths.RootDirectory, "sync");
        var newHistory = Path.Combine(newPaths.RootDirectory, "sync");
        desktop.DefaultRequestHeaders.Authorization = new("Bearer", await Post(desktop, "/spaces", new { name="电脑" }, "token"));
        async Task Join(HttpClient device, string name)
        {
            var code = await Post(desktop, "/invites", new {}, "code");
            device.DefaultRequestHeaders.Authorization = new("Bearer", await Post(device, "/join", new { code, name }, "token"));
        }
        await Join(oldPhone, "旧手机");
        await oldLibrary.Archive.SetPersonalRatingAsync(42, "合成作品", 8.5);
        await Sync(oldPhone, oldDb, oldHistory);
        await oldLibrary.Archive.SetPersonalRatingAsync(42, "合成作品", 10);
        var pending = await DeviceSyncClient.PreviewAsync(oldPhone, oldDb, oldHistory);

        var members = await desktop.GetFromJsonAsync<SyncDevice[]>("/devices");
        var lost = Assert.Single(members!, m => !m.Current);
        using var revoke = await desktop.PostAsJsonAsync("/devices/revoke", new { lost.Id });
        revoke.EnsureSuccessStatusCode();
        var denied = await Assert.ThrowsAsync<HttpRequestException>(() =>
            DeviceSyncClient.ConfirmAsync(oldPhone, oldDb, pending, new()));
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Equal(10, (await oldLibrary.Archive.GetArchiveAsync(42))!.PersonalRating);

        await newLibrary.Archive.SetPersonalRatingAsync(42, "合成作品", 6.5);
        await Join(replacement, "新手机");
        var review = await DeviceSyncClient.PreviewAsync(replacement, newDb, newHistory);
        var row = Assert.Single(review.Rows);
        Assert.True(row.Conflict);
        Assert.Equal((SyncField.Rating, (double?)6.5, (double?)8.5), (row.Field, row.Local, row.Remote));
        Assert.Equal(6.5, (await newLibrary.Archive.GetArchiveAsync(42))!.PersonalRating);
        await DeviceSyncClient.ConfirmAsync(replacement, newDb, review, new() { [(42, SyncField.Rating)] = true });
        Assert.Equal(8.5, (await newLibrary.Archive.GetArchiveAsync(42))!.PersonalRating);
    }
    private static async Task<string> Post(HttpClient client, string route, object data, string property)
    {
        using var resp = await client.PostAsJsonAsync(route, data);
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty(property).GetString()!;
    }

    private static async Task<Dictionary<int, SyncWork>> Sync(HttpClient http, SqliteConnectionFactory db, string history)
    {
        var preview = await DeviceSyncClient.PreviewAsync(http, db, history);
        Assert.DoesNotContain(preview.Rows, row => row.Conflict);
        return await DeviceSyncClient.ConfirmAsync(http, db, preview, new());
    }
}
