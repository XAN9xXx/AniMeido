using AniMeido.Contracts.Models;
using AniMeido.Mobile;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;

namespace AniMeido.Tests;

public sealed class MobileLibraryTests
{
    private static Anime Work(int id, int? day = null, DateOnly? start = null) =>
        new(id, $"作品 {id}", null, [], start, null, "", 2026, 10, day);

    [Fact]
    public async Task PortableBackup_RejectsNullRowsAsInvalidInput()
    {
        using var paths = new MockAppDataPaths();
        _ = await MobileLibrary.OpenAsync(paths);
        var path = Path.Combine(Path.GetDirectoryName(paths.DatabasePath)!, "invalid.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create))
        {
            zip.CreateEntry("screenshots.json");
            zip.CreateEntry("sha256.txt");
            using var writer = new StreamWriter(zip.CreateEntry("data.json").Open());
            writer.Write("""{"schemaVersion":6,"idSpace":"animeido-public","tracking":[null]}""");
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => MobileLibrary.PreviewPortableAsync(path));
    }

    [Fact]
    public async Task PortableBackup_PreviousRecordsStayUntilConfirmationAndPicturesAreRelocated()
    {
        using var source = new MockAppDataPaths();
        using var target = new MockAppDataPaths();
        var from = await MobileLibrary.OpenAsync(source);
        await from.MarkAsync(Work(8), AnimeTrackingStatus.Watching);
        await from.Archive.SetSummaryNoteAsync(8, "作品 8", "备份笔记");
        await from.Archive.AddEntryForWorkAsync(8, "作品 8", 3, "第三集");
        await from.SaveSharedPngAsync(new MemoryStream([1, 2, 3]), 1, 1);
        var archive = Path.Combine(Path.GetDirectoryName(source.DatabasePath)!, "portable.zip");
        await from.ExportPortableAsync(archive);
        var to = await MobileLibrary.OpenAsync(target);
        await to.MarkAsync(Work(9), AnimeTrackingStatus.Completed);
        var preview = await MobileLibrary.PreviewPortableAsync(archive);
        Assert.Equal((1, 1, 1, 1), (preview.Marks, preview.Archives, preview.Entries, preview.Images));
        Assert.Null(await to.Archive.GetArchiveAsync(8));
        await to.RestorePortableAsync(archive);
        Assert.Equal("备份笔记", (await to.Archive.GetArchiveAsync(8))!.SummaryNote);
        Assert.Equal(2, (await to.ReadAsync(default)).Count);
        var image = Assert.Single(await to.Archive.GetScreenshotsAsync());
        Assert.True(to.IsPrivatePicture(image.FilePath));
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(image.FilePath));
    }

    [Fact]
    public async Task PortableBackup_PreviewsWorkPreferencesAndHabitsBeforeMergingThem()
    {
        using var source = new MockAppDataPaths();
        using var target = new MockAppDataPaths();
        var from = await MobileLibrary.OpenAsync(source);
        var habits = new PreferenceHabits(CompletionHabit.Ignore, 8, 5.5);
        var preference = new WorkPreference(WorkAttitude.Neutral, true);
        await from.Archive.Preferences.SetHabitsAsync(habits);
        await from.Archive.Preferences.SetWorkAsync(8, preference);
        var path = Path.Combine(Path.GetDirectoryName(source.DatabasePath)!, "preferences.zip");
        await from.ExportPortableAsync(path);

        var to = await MobileLibrary.OpenAsync(target);
        var existing = new WorkPreference(WorkAttitude.Like);
        await to.Archive.Preferences.SetWorkAsync(8, existing);
        await to.Archive.Preferences.SetWorkAsync(9, existing);
        var preview = await MobileLibrary.PreviewPortableAsync(path);
        Assert.Equal(1, preview.WorkPreferences);
        Assert.True(preview.HasHabits);
        Assert.Equal(existing, await to.Archive.Preferences.GetWorkAsync(8));

        await to.RestorePortableAsync(path);
        Assert.Equal(habits, await to.Archive.Preferences.GetHabitsAsync());
        Assert.Equal(preference, await to.Archive.Preferences.GetWorkAsync(8));
        Assert.Equal(existing, await to.Archive.Preferences.GetWorkAsync(9));
    }

    [Fact]
    public async Task PortableBackup_RejectsUnknownFileBeforeWriting()
    {
        using var paths = new MockAppDataPaths();
        var mobile = await MobileLibrary.OpenAsync(paths);
        await mobile.MarkAsync(Work(7), AnimeTrackingStatus.Watching);
        var path = Path.Combine(Path.GetDirectoryName(paths.DatabasePath)!, "bad.zip");
        await File.WriteAllTextAsync(path, "not a backup");
        await Assert.ThrowsAsync<InvalidDataException>(() => mobile.RestorePortableAsync(path));
        Assert.Equal(7, Assert.Single(await mobile.ReadAsync(default)).Work.ID);
    }

    [Fact]
    public async Task SharedPicture_StaysPrivateAndCanBeLinkedWithoutChangingNotes()
    {
        using var paths = new MockAppDataPaths();
        var mobile = await MobileLibrary.OpenAsync(paths);
        var bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+rR7sAAAAASUVORK5CYII=");
        await mobile.SaveSharedPngAsync(new MemoryStream(bytes), 1, 1);
        var pic = Assert.Single(await mobile.Archive.GetScreenshotsAsync());
        Assert.Null(pic.AnimeId);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(pic.FilePath));
        Assert.True(mobile.IsPrivatePicture(pic.FilePath));
        Assert.False(mobile.IsPrivatePicture(paths.DatabasePath));
        await mobile.Archive.LinkSharedPictureAsync(pic.ScreenshotId, 1, "作品 1");
        Assert.Equal(1, Assert.Single(await mobile.Archive.GetArchiveListAsync()).ScreenshotCount);
        await mobile.Archive.SetSummaryNoteAsync(1, "作品 1", "笔记");
        await mobile.Archive.LinkSharedPictureAsync(pic.ScreenshotId, 1, "作品 1");
        Assert.Equal("笔记", (await mobile.Archive.GetArchiveAsync(1))!.SummaryNote);
        await Assert.ThrowsAsync<InvalidOperationException>(() => mobile.Archive.LinkSharedPictureAsync("missing", 2, "作品 2"));
        Assert.Null(await mobile.Archive.GetArchiveAsync(2));
    }

    [Fact]
    public async Task SyncedMarks_LoadMissingPosterAndTitleThenReopenOffline()
    {
        using var paths = new MockAppDataPaths();
        var mobile = await MobileLibrary.OpenAsync(paths);
        await mobile.Tracking.SetStatusAsync(42, AnimeTrackingStatus.Completed);
        using var client = new HttpClient(new CatalogHandler());
        var catalog = MetadataDataSource.Create(client, mobile.Cache, NullLogger<MetadataDataSource>.Instance);
        List<int> missing = [];
        var local = await mobile.ReadAsync(default, missing);
        Assert.Equal(42, Assert.Single(local).Work.ID);
        Assert.Equal([42], missing);
        var works = await mobile.LoadMissingAsync(missing, catalog, default);
        Assert.Equal("合成作品", Assert.Single(works).Title);
        var shelf = await mobile.ReadAsync(default);
        Assert.Equal(("合成作品", AnimeTrackingStatus.Completed), (shelf.Single().Work.Title, shelf.Single().Status));
        var reopened = await MobileLibrary.OpenAsync(paths);
        Assert.Equal("合成作品", (await reopened.ReadAsync(default)).Single().Work.Title);
    }
    [Fact]
    public async Task BadDisplaySnapshotDoesNotHideLocalMarksOrOtherTitles()
    {
        using var paths = new MockAppDataPaths();
        var mobile = await MobileLibrary.OpenAsync(paths);
        await mobile.MarkAsync(Work(1), AnimeTrackingStatus.Watching);
        await mobile.MarkAsync(Work(2), AnimeTrackingStatus.Completed);
        await mobile.Cache.SetCacheAsync("mobile:shelf:2", "{", TimeSpan.FromDays(1));
        List<int> missing = [];
        var shelf = await mobile.ReadAsync(default, missing);
        Assert.Equal([2], missing);
        Assert.Contains(shelf, x => x.Work.Title == "作品 1" && x.Status == AnimeTrackingStatus.Watching);
        Assert.Contains(shelf, x => x.Work.ID == 2 && x.Status == AnimeTrackingStatus.Completed);
    }

    [Fact]
    public async Task MarkAndUnmark_AreReadBackAfterReopeningWithoutNetwork()
    {
        using var paths = new MockAppDataPaths();
        var store = await MobileLibrary.OpenAsync(paths);
        await store.MarkAsync(Work(24), AnimeTrackingStatus.Watching);
        var reopened = await MobileLibrary.OpenAsync(paths);
        var item = Assert.Single(await reopened.ReadAsync(default));
        Assert.Equal((24, "作品 24", AnimeTrackingStatus.Watching), (item.Work.ID, item.Work.Title, item.Status));
        await reopened.MarkAsync(item.Work, AnimeTrackingStatus.None);
        Assert.Empty(await (await MobileLibrary.OpenAsync(paths)).ReadAsync(default));
    }

    [Fact]
    public void Schedule_UsesOnlyTrackedAiringWorksAndSeparatesNextKnownDay()
    {
        var sunday = new DateOnly(2026, 11, 29);
        var items = MobileLibrary.Schedule([Work(1, 7), Work(2, 1), Work(3, 7), Work(4), Work(5, 7, sunday.AddDays(14))],
            new HashSet<int> { 1, 2, 4, 5 }, sunday);
        Assert.Equal([1], items.Where(x => x.Date == sunday).Select(x => x.Work.ID));
        Assert.Equal(2, items[1].Work.ID);
        Assert.Equal(sunday.AddDays(1), items[1].Date);
    }

    [Fact]
    public async Task LocalPlan_EditingPreservesMarkAndSurvivesReopen_LeavingPlanToWatchRemovesFromToday()
    {
        using var paths = new MockAppDataPaths();
        var library = await MobileLibrary.OpenAsync(paths);
        await library.MarkAsync(Work(8), AnimeTrackingStatus.PlanToWatch);
        await library.MarkAsync(Work(9), AnimeTrackingStatus.Watching);
        var draft = Assert.Single(await library.ReadPlansAsync(default));
        Assert.Equal(8, draft.Id);
        Assert.Null(draft.Date);
        var target = new DateOnly(2026, 12, 3);
        await library.SavePlanAsync(draft.Id, draft.Title, AniMeido.Plugin.Base.Models.AnimePlanPriority.High, target);
        var reopened = await MobileLibrary.OpenAsync(paths);
        var saved = Assert.Single(await reopened.ReadPlansAsync(default));
        Assert.Equal((target, AniMeido.Plugin.Base.Models.AnimePlanPriority.High), (saved.Date, saved.Priority));
        Assert.Equal(AnimeTrackingStatus.PlanToWatch, await reopened.Tracking.GetStatusAsync(8));
        await reopened.MarkAsync(Work(8), AnimeTrackingStatus.Completed);
        Assert.Empty(await reopened.ReadPlansAsync(default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => reopened.SavePlanAsync(8, saved.Title, saved.Priority, target));
    }

    [Fact]
    public async Task ReminderRejectedBySystemLeavesPlanButNoPendingAlarm()
    {
        using var paths = new MockAppDataPaths();
        var library = await MobileLibrary.OpenAsync(paths);
        await library.MarkAsync(Work(8), AnimeTrackingStatus.PlanToWatch);
        await library.SavePlanAsync(8, "补番", AniMeido.Plugin.Base.Models.AnimePlanPriority.Normal, null);
        var future = DateTimeOffset.UtcNow.AddHours(1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => library.AddLocalReminderAsync(8, future, _ => throw new InvalidOperationException()));
        Assert.Empty(await library.Plans.GetRemindersAsync(8, AniMeido.Plugin.Base.Models.PlanReminderState.Pending));
        await library.AddLocalReminderAsync(8, future, r => Assert.Equal(future, r.ScheduledFor));
        var pending = Assert.Single(await library.Plans.GetRemindersAsync(8, AniMeido.Plugin.Base.Models.PlanReminderState.Pending));
        await library.MarkAsync(Work(8), AnimeTrackingStatus.Completed);
        Assert.False(await library.Plans.TryMarkReminderHandledAsync(pending.ReminderId));
    }

    [Fact]
    public async Task SavingMobileNoteAndFirstReflectionNeverReplacesRatingTagsOrMark()
    {
        using var paths = new MockAppDataPaths();
        var library = await MobileLibrary.OpenAsync(paths);
        await library.MarkAsync(Work(41), AnimeTrackingStatus.Watching);
        await library.Archive.SaveArchiveWithTagsAsync(41, "原名", 7.5, "旧正文", ["保留标签"]);
        await library.Archive.SetSummaryNoteAsync(41, "新名", "新正文");
        await library.Archive.AddEntryForWorkAsync(41, "新名", 3, "第三集的感想");
        await library.Archive.AddEntryForWorkAsync(42, "只有感想", null, "第一条");
        var reopened = await MobileLibrary.OpenAsync(paths);
        var existing = await reopened.Archive.GetArchiveAsync(41);
        Assert.Equal(("新正文", 7.5), (existing!.SummaryNote, existing.PersonalRating));
        Assert.Equal(["保留标签"], await reopened.Archive.GetAnimeTagsAsync(41));
        Assert.Equal(AnimeTrackingStatus.Watching, await reopened.Tracking.GetStatusAsync(41));
        Assert.Equal(3, Assert.Single(await reopened.Archive.GetEntriesAsync(41)).EpisodeNumber);
        var stats = await reopened.Archive.GetStatisticsAsync();
        Assert.Equal((2, 2), (stats.ArchiveCount, stats.EntryCount));
    }

    [Fact]
    public void CalendarDay_IncludesUnmarkedWorksButNotUnknownDaysOrFuturePremieres()
    {
        var monday = new DateOnly(2026, 11, 30);
        var season = new[] { Work(1, 1), Work(2, 1, monday), Work(3, 2), Work(4), Work(5, 1, monday.AddDays(7)) };
        Assert.Equal([1, 2], MobileLibrary.CalendarDay(season, monday).Select(w => w.ID));
        Assert.Equal([2], MobileLibrary.CalendarDay(season, monday, new HashSet<int> { 2, 3 }).Select(w => w.ID));
        Assert.Equal([3], MobileLibrary.CalendarDay(season, monday.AddDays(1)).Select(w => w.ID));
        Assert.Empty(MobileLibrary.CalendarDay(season, monday.AddDays(2)));
    }

    [Fact]
    public async Task CatalogSelection_CanBeMarkedAndDisplayedOnItsBroadcastDay()
    {
        using var paths = new MockAppDataPaths();
        using var client = new HttpClient(new CatalogHandler());
        var mobile = await MobileLibrary.OpenAsync(paths);
        var catalog = MetadataDataSource.Create(client, mobile.Cache, NullLogger<MetadataDataSource>.Instance);
        var (hits, total, _) = await catalog.SearchByKeywordAsync("合成作品", 0, default);
        Assert.Equal(1, total);
        var detail = await catalog.GetAnimeDetailAsync(Assert.Single(hits).ID, default);
        Assert.Equal("合成作品", detail!.Title);
        await mobile.MarkAsync(detail, AnimeTrackingStatus.Watching);
        var tracked = await mobile.Tracking.GetAnimeIdsByStatusAsync(AnimeTrackingStatus.Watching);
        var result = MobileLibrary.Schedule(await catalog.GetCurrentBroadcastScheduleAsync(default),
            tracked.ToHashSet(), new DateOnly(2026, 11, 29));
        Assert.Equal(42, Assert.Single(result).Work.ID);
    }

    [Theory]
    [InlineData(174, 261)]
    [InlineData(159, 239)]
    [InlineData(0, 0)]
    public void PosterSize_DependsOnViewportNotDecodedImage(int width, int height)
    {
        Assert.Equal(height, PosterLayout.HeightForWidth(width));
    }

    [Theory]
    [InlineData(270, 1, 1)]
    [InlineData(320, 1, 2)]
    [InlineData(392, 1, 2)]
    [InlineData(600, 1, 3)]
    [InlineData(800, 1, 4)]
    [InlineData(392, 1.6, 1)]
    public void PosterColumns_FitListWidthAndLeaveRoomForScaledText(double width, double fontScale, int columns)
        => Assert.Equal(columns, PosterLayout.Columns(width, fontScale));

    [Theory]
    [InlineData(160, 240, 400, 800)]
    [InlineData(160, 240, 800, 400)]
    public void OpenPoster_FitsInAvailableAreaWithoutCroppingOrDrifting(int w, int h, int targetW, int targetH)
    {
        var (scale, x, y) = PosterLayout.FitDetail(w, h, targetW, targetH);
        Assert.True(w * scale <= targetW && h * scale <= targetH);
        Assert.Equal(targetW * .5, x + w * scale * .5, 6);
        Assert.Equal(targetH * .5, y + h * scale * .5, 6);
    }

    [Fact]
    [Trait("Category", "Mechanism")]
    public void CoverHandoff_KeepsTheSameCropBoxAndTransformForBothResolutions()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "AniMeido.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var page = System.Xml.Linq.XDocument.Load(Path.Combine(root.FullName, "AniMeido.Mobile", "MobileShell.xaml"));
        var name = System.Xml.Linq.XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml");
        var preview = page.Descendants().Single(e => (string?)e.Attribute(name) == "MovingCover");
        var full = page.Descendants().Single(e => (string?)e.Attribute(name) == "Artwork");
        Assert.Same(preview.Parent, full.Parent);
        Assert.Contains(preview.Parent!.Descendants(), e => (string?)e.Attribute(name) == "HeroTransform");
        foreach (var image in new[] { preview, full })
        {
            Assert.Equal("Uniform", (string?)image.Attribute("Stretch"));
            Assert.Null(image.Attribute("Width"));
            Assert.Null(image.Attribute("HorizontalAlignment"));
        }
    }

    [Fact]
    public void ReturnToCard_UsesItsLastKnownBoundsWhenTheLiveCardWasRecycled()
    {
        var opening = (X: 196d, Y: 230d, Width: 168d, Height: 252d);
        var reordered = (X: 16d, Y: 110d, Width: 150d, Height: 225d);
        Assert.Equal(opening, PosterLayout.ReturnTarget(null, opening));
        Assert.Equal(opening, PosterLayout.ReturnTarget((0, 0, 0, 0), opening));
        Assert.Equal(reordered, PosterLayout.ReturnTarget(reordered, opening));
    }

    [Theory]
    [InlineData(340, 0, -80, 420, 0)]
    [InlineData(780, 0, -90, 820, 50)]
    [InlineData(820, 90, 60, 820, 30)]
    [InlineData(820, 30, 90, 760, 0)]
    [InlineData(350, 0, 80, 340, 0)]
    [InlineData(820, 190, -60, 820, 200)]
    public void DetailsSwipe_SharesDistanceBetweenSheetAndBody(double height, double offset,
        double fingerDelta, double expectedHeight, double expectedOffset)
    {
        Assert.Equal((expectedHeight, expectedOffset), SheetDrag.Step(height, offset, fingerDelta, 340, 820, 200));
    }

    [Fact]
    public void ShelfFilter_RetainsBookOrderAndReflectsChangedMarks()
    {
        var shelf = new PosterItems();
        shelf.Append([Work(3), Work(1), Work(2)]);
        var watching = AnimeTrackingStatus.Watching;
        var marks = new Dictionary<int, AnimeTrackingStatus> { [1] = AnimeTrackingStatus.Completed, [2] = watching, [3] = watching };
        Assert.Same(shelf, shelf.FilterByStatus(null, marks));
        Assert.Equal([3, 2], shelf.FilterByStatus(watching, marks).Select(w => w.ID));
        marks[3] = AnimeTrackingStatus.Completed;
        Assert.Equal([2], shelf.FilterByStatus(watching, marks).Select(w => w.ID));
        Assert.Equal(3, shelf.Count);
    }

    [Fact]
    public void SearchShelf_IntersectsStatusWithLocalTitlesAndAliasesWithoutChangingOrder()
    {
        var shelf = new PosterItems();
        shelf.Append([Work(3) with { Title = "GIRLS und PANZER" },
            Work(1) with { Title = "少女与战车", AlternateTitles = ["Girls und Panzer"] },
            Work(2) with { Title = "Girls und Panzer 剧场版" }]);
        var watching = AnimeTrackingStatus.Watching;
        var marks = new Dictionary<int, AnimeTrackingStatus> { [3] = watching, [1] = watching, [2] = AnimeTrackingStatus.Completed };
        Assert.Equal([3, 1], shelf.FilterByStatus(watching, marks, "  panZer ").Select(w => w.ID));
        Assert.Equal([1], shelf.FilterByStatus(null, marks, "战车").Select(w => w.ID));
        Assert.Empty(shelf.FilterByStatus(watching, marks, "剧场版"));
        Assert.Same(shelf, shelf.FilterByStatus(null, marks, "  "));
    }

    [Fact]
    public void NextPosterPage_AppendsWithoutRecreatingVisibleItems()
    {
        var posters = new PosterItems();
        var first = Work(1);
        posters.Append([first, Work(2)]);
        var changes = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
        posters.CollectionChanged += (_, e) => changes.Add(e.Action);
        posters.Append([Work(2), Work(3)]);
        Assert.Same(first, posters[0]);
        Assert.Equal([1, 2, 3], posters.Select(w => w.ID));
        Assert.Equal([System.Collections.Specialized.NotifyCollectionChangedAction.Add], changes);
        posters.Clear();
        posters.Append([first]);
        Assert.Same(first, Assert.Single(posters));
    }

    [Fact]
    public void WarmThumbnail_SurvivesRebindAndEvictsLeastRecentlyViewedByBytes()
    {
        var cache = new ThumbnailCache<object>(10);
        var first = new object();
        cache.Put("a", first, 4);
        cache.Put("b", new(), 4);
        Assert.Same(first, cache.Get("a"));
        cache.Put("c", new(), 5);
        Assert.Null(cache.Get("b"));
        Assert.Same(first, cache.Get("a"));
        cache.Put("huge", new(), 12);
        Assert.Null(cache.Get("huge"));
        Assert.Same(first, cache.Get("a"));
    }

    private sealed class CatalogHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            const string work = """{"id":42,"broadcastWeekday":7,"names":[{"kind":"main","lang":"zh-Hans","text":"合成作品"}]}""";
            var json = (request.Method.Method, request.RequestUri!.AbsolutePath) switch
            {
                ("HEAD", "/v1/works") => "",
                ("GET", "/v1/search") => """{"total":1,"items":[{"id":42}]}""",
                ("GET", "/v1/works/42") => "{\"data\":" + work + "}",
                ("GET", "/v1/works" or "/v1/works/airing") => "{\"total\":1,\"items\":[" + work + "]}",
                _ => throw new InvalidOperationException("Unexpected catalog request")
            };
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
            response.Headers.Add("X-Data-Version", "test");
            return Task.FromResult(response);
        }
    }
}
