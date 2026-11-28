using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public class DeviceSyncTests
{
    [Fact]
    public async Task TwoLibraries_MergeSeparateFieldsAndRetainHalfPointsWithoutSharingNotes()
    {
        using var phone = new MockAppDataPaths();
        using var desktop = new MockAppDataPaths();
        await Mobile.MobileLibrary.OpenAsync(phone);
        await Mobile.MobileLibrary.OpenAsync(desktop);
        var a = new SqliteConnectionFactory(phone);
        var b = new SqliteConnectionFactory(desktop);
        await new TrackingService(a).SetStatusAsync(12, AnimeTrackingStatus.Watching);
        var archive = new ArchiveService(b);
        await archive.UpsertArchiveAsync(12, "合成作品", 7, "私人笔记");
        await archive.SetPersonalRatingAsync(12, "合成作品", 7.5);
        var left = await DeviceSync.ReadAsync(a);
        var right = await DeviceSync.ReadAsync(b);
        var rows = DeviceSync.Preview(new(), left, right);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.False(row.Conflict));
        Assert.Equal(7.5, rows.Single(r => r.Field == SyncField.Rating).Proposed);
        await archive.SetPersonalRatingAsync(12, "合成作品", null);
        Assert.Equal("私人笔记", (await archive.GetArchiveAsync(12))!.SummaryNote);
        Assert.Empty(await DeviceSync.ReadAsync(b));
    }

    [Fact]
    public void Preview_DistinguishesRemovalFromAbsenceAndConflictsPerField()
    {
        Dictionary<int, SyncWork> baseline = new() { [21] = new(1, 5.5) };
        Dictionary<int, SyncWork> local = new() { [21] = new(null, 6.5) };
        Dictionary<int, SyncWork> remote = new() { [21] = new(1, 8) };
        var rows = DeviceSync.Preview(baseline, local, remote);
        var mark = Assert.Single(rows, r => r.Field == SyncField.Mark);
        Assert.False(mark.Conflict);
        Assert.Null(mark.Proposed);
        var rating = Assert.Single(rows, r => r.Field == SyncField.Rating);
        Assert.True(rating.Conflict);
        Assert.Equal(6.5, rating.Local);
        Assert.Equal(8, rating.Remote);
        Assert.Empty(DeviceSync.Preview(baseline, local, local));
    }
    [Fact]
    public async Task ConfirmedPreview_RefusesStaleLocalAndKeepsUnrelatedArchiveFields()
    {
        using var paths = new MockAppDataPaths();
        var phone = await Mobile.MobileLibrary.OpenAsync(paths);
        var db = new SqliteConnectionFactory(paths);
        var archive = new ArchiveService(db);
        await archive.UpsertArchiveAsync(4, "合成作品", 7.5, "本机笔记");
        var local = await DeviceSync.ReadAsync(db);
        Dictionary<int, SyncWork> remote = new() { [4] = new(2, 8) };
        var rows = DeviceSync.Preview(new(), local, remote);
        Assert.Throws<InvalidOperationException>(() => DeviceSync.Resolve(local, rows, new()));
        var resolved = DeviceSync.Resolve(local, rows, new() { [(4, SyncField.Rating)] = true });
        await DeviceSync.ApplyLocalAsync(db, local, resolved);
        Assert.Equal(8, (await archive.GetArchiveAsync(4))!.PersonalRating);
        Assert.Equal("合成作品", (await archive.GetArchiveAsync(4))!.TitleSnapshot);
        Assert.Equal("本机笔记", (await archive.GetArchiveAsync(4))!.SummaryNote);
        Assert.Equal(AnimeTrackingStatus.PlanToWatch, await phone.Tracking.GetStatusAsync(4));
        await Assert.ThrowsAsync<InvalidOperationException>(() => DeviceSync.ApplyLocalAsync(db, local, new()));
        await DeviceSync.ApplyLocalAsync(db, resolved, new());
        Assert.Empty(await DeviceSync.ReadAsync(db));
        Assert.Equal("本机笔记", (await archive.GetArchiveAsync(4))!.SummaryNote);
    }}
