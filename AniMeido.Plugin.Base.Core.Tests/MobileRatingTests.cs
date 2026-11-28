using AniMeido.Mobile;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class MobileRatingTests
{
    [Fact]
    public async Task HalfPointRating_ReopensWithoutTrackingAndClearingItKeepsNotesAndTags()
    {
        using var paths = new MockAppDataPaths();
        var mobile = await MobileLibrary.OpenAsync(paths);
        await mobile.Archive.SaveArchiveWithTagsAsync(12, "测试作品", null, "测试笔记", ["标签"]);
        await mobile.Archive.SetPersonalRatingAsync(12, "测试作品", 8.5);
        var reopened = await MobileLibrary.OpenAsync(paths);
        Assert.Equal(8.5, (await reopened.Archive.GetArchiveAsync(12))!.PersonalRating);
        Assert.Null(await reopened.Tracking.GetStatusAsync(12));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            reopened.Archive.SetPersonalRatingAsync(12, "测试作品", 8.3));
        Assert.Equal(8.5, (await reopened.Archive.GetArchiveAsync(12))!.PersonalRating);
        await reopened.Archive.SetPersonalRatingAsync(12, "测试作品", null);
        var archive = await reopened.Archive.GetArchiveAsync(12);
        Assert.Null(archive!.PersonalRating);
        Assert.Equal("测试笔记", archive.SummaryNote);
        Assert.Equal(["标签"], await reopened.Archive.GetAnimeTagsAsync(12));
    }
}
