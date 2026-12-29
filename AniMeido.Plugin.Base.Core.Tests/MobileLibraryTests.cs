using AniMeido.Contracts.Models;
using AniMeido.Mobile;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using Microsoft.Extensions.Logging.Abstractions;
using System.IO.Compression;
using System.Net;

namespace AniMeido.Tests;

public sealed class MobileLibraryTests
{
    private static Anime Work(int id, int? day = null, DateOnly? start = null) =>
        new(id, $"作品 {id}", null, [], start, null, "", 2026, 10, day);

    [Theory]
    [InlineData(PersonalDatabaseSchema.OfflineVersion)]
    [InlineData(PersonalDatabaseSchema.CurrentVersion + 1)]
    public async Task OpeningAnUnmappedOrNewerLibraryPreservesItsVersionAndMarks(int version)
    {
        using var paths = new MockAppDataPaths();
        var database = new SqliteConnectionFactory(paths);
        using (var connection = await database.OpenAsync())
        {
            await PersonalDatabaseFixture.CreateOfflineSchemaAsync(connection);
            using var seed = connection.CreateCommand();
            seed.CommandText = $"""
                INSERT INTO tracking VALUES(73, $status, '2026-12-10');
                PRAGMA user_version = {version};
                """;
            seed.Parameters.AddWithValue("$status", (int)AnimeTrackingStatus.Completed);
            await seed.ExecuteNonQueryAsync();
        }

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => MobileLibrary.OpenAsync(paths));
        Assert.Contains(version == PersonalDatabaseSchema.OfflineVersion ? "暂时无法打开" : "新版", failure.Message);
        using var reopened = await database.OpenAsync();
        Assert.Equal(version, await PersonalDatabaseSchema.GetSchemaVersionAsync(reopened));
        using var read = reopened.CreateCommand();
        read.CommandText = "SELECT Status FROM tracking WHERE AnimeID = 73";
        Assert.Equal((long)AnimeTrackingStatus.Completed, await read.ExecuteScalarAsync());
    }

    [Fact]
    public async Task PortableBackup_RejectsNullRowsAsInvalidInput()
    {
        using var paths = new MockAppDataPaths();
        _ = await MobileLibrary.OpenAsync(paths);
        var path = Path.Combine(paths.RootDirectory, "invalid.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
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
        var archive = Path.Combine(source.RootDirectory, "portable.zip");
        await from.ExportPortableAsync(archive);
        var to = await MobileLibrary.OpenAsync(target);
        await to.MarkAsync(Work(9), AnimeTrackingStatus.Completed);
        var preview = await MobileLibrary.PreviewPortableAsync(archive);
        Assert.Equal((1, 1, 1, 1), (preview.Marks, preview.Archives, preview.Entries, preview.Images));
        Assert.Null(await to.Archive.GetArchiveAsync(8));
        await to.RestorePortableAsync(archive);
        Assert.Equal("备份笔记", (await to.Archive.GetArchiveAsync(8))!.SummaryNote);
        Assert.Equal(2, (await to.ReadAsync(default)).Count);
        var image = Assert.Single(await to.ArchiveQueries.LoadPicturesAsync());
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
        var path = Path.Combine(source.RootDirectory, "preferences.zip");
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
        var path = Path.Combine(paths.RootDirectory, "bad.zip");
        await File.WriteAllTextAsync(path, "not a backup");
        await Assert.ThrowsAsync<InvalidDataException>(() => mobile.RestorePortableAsync(path));
        Assert.Equal(7, Assert.Single(await mobile.ReadAsync(default)).Work.ID);
    }

    [Theory]
    [InlineData("data.json")]
    [InlineData("screenshots.json")]
    [InlineData("sha256.txt")]
    public async Task PortableBackup_MissingPartCannotOverwriteANewerLocalChoice(string missing)
    {
        using var paths = new MockAppDataPaths();
        var library = await MobileLibrary.OpenAsync(paths);
        await library.MarkAsync(Work(7), AnimeTrackingStatus.Watching);
        var file = Path.Combine(paths.RootDirectory, "incomplete.zip");
        await library.ExportPortableAsync(file);
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Update))
            zip.GetEntry(missing)!.Delete();
        await library.MarkAsync(Work(7), AnimeTrackingStatus.Completed);

        var failure = await Assert.ThrowsAsync<InvalidDataException>(() => library.RestorePortableAsync(file));
        Assert.Contains("完整档案 ZIP", failure.Message);
        Assert.Equal(AnimeTrackingStatus.Completed, await library.Tracking.GetStatusAsync(7));
    }

    [Fact]
    public async Task InterruptedShareRemovesOnlyThePartialFileAndDoesNotCreateAnArchiveRow()
    {
        using var paths = new MockAppDataPaths();
        var library = await MobileLibrary.OpenAsync(paths);
        await library.SaveSharedPngAsync(new MemoryStream([1, 2, 3]), 1, 1);
        var kept = Assert.Single(await library.ArchiveQueries.LoadPicturesAsync());

        using var incoming = new InterruptedPicture();
        await Assert.ThrowsAsync<IOException>(() => library.SaveSharedPngAsync(incoming, 1, 1));
        Assert.Equal(kept.FilePath, Assert.Single(Directory.EnumerateFiles(library.PictureRoot)));
        Assert.Equal(kept.ScreenshotId, Assert.Single(await library.ArchiveQueries.LoadPicturesAsync()).ScreenshotId);
    }

    private sealed class InterruptedPicture : MemoryStream
    {
        public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
        {
            await destination.WriteAsync(new byte[] { 4, 5 }, cancellationToken);
            throw new IOException("图片分享中断");
        }
    }

    [Fact]
    public async Task SharedPicture_StaysPrivateAndCanBeLinkedWithoutChangingNotes()
    {
        using var paths = new MockAppDataPaths();
        var mobile = await MobileLibrary.OpenAsync(paths);
        var bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+rR7sAAAAASUVORK5CYII=");
        await mobile.SaveSharedPngAsync(new MemoryStream(bytes), 1, 1);
        var pic = Assert.Single(await mobile.ArchiveQueries.LoadPicturesAsync());
        Assert.Null(pic.AnimeId);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(pic.FilePath));
        Assert.True(mobile.IsPrivatePicture(pic.FilePath));
        Assert.False(mobile.IsPrivatePicture(paths.DatabasePath));
        await mobile.Archive.LinkSharedPictureAsync(pic.ScreenshotId, 1, "作品 1");
        Assert.Equal(1, Assert.Single(await mobile.ArchiveQueries.LoadArchivesAsync()).ScreenshotCount);
        Assert.Equal(pic.ScreenshotId, Assert.Single(await mobile.ArchiveQueries.LoadPicturesAsync(1)).ScreenshotId);
        Assert.Empty(await mobile.ArchiveQueries.LoadPicturesAsync(2));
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "Mechanism")]
    public async Task ShelfAndPlanDrafts_QueryColdSnapshotsOnceAndReuseWarmEntries(bool plans)
    {
        using var paths = new MockAppDataPaths();
        var writer = await MobileLibrary.OpenAsync(paths);
        await writer.MarkAsync(Work(31) with { Title = "Zulu" }, AnimeTrackingStatus.PlanToWatch);
        await writer.MarkAsync(Work(5) with { Title = "Alpha" }, AnimeTrackingStatus.PlanToWatch);
        await writer.MarkAsync(Work(2), AnimeTrackingStatus.PlanToWatch);
        await writer.SavePlanAsync(2, "已排期", AnimePlanPriority.High, null);
        await writer.MarkAsync(Work(19), AnimeTrackingStatus.Blocked);

        var library = await MobileLibrary.OpenAsync(paths);
        var tracking = await library.Tracking.GetAllTrackingAsync();
        var reads = 0;
        // 本测试独占临时库，串行打开的连接复用同一池中句柄。直接计 SQL，不以耗时推断查询次数。
        using (var connection = await library.Database.OpenAsync())
            SQLitePCL.raw.sqlite3_trace(connection.Handle!, (object _, string sql) =>
            {
                if (sql.Contains("FROM cache", StringComparison.OrdinalIgnoreCase)) reads++;
            }, null);

        for (int pass = 0; pass < 2; pass++)
        {
            if (plans)
            {
                var rows = await library.ReadPlansAsync(default);
                Assert.Equal(["已排期", "Alpha", "Zulu"], rows.Select(p => p.Title));
            }
            else
            {
                List<int> missing = [];
                var rows = await library.ReadAsync(default, missing);
                Assert.Empty(missing);
                Assert.Equal(tracking.Select(t => (t.AnimeId, t.Status)), rows.Select(r => (r.Work.ID, r.Status)));
                Assert.Contains(rows, row => row.Work.ID == 19 && row.Status == AnimeTrackingStatus.Blocked);
            }
            Assert.Equal(1, reads);
        }
    }

    [Fact]
    public async Task Shelf_MixedHotColdAndExpiredSnapshotsReportOnlyUnusableRecordsInTrackingOrder()
    {
        using var paths = new MockAppDataPaths();
        var writer = await MobileLibrary.OpenAsync(paths);
        foreach (int id in new[] { 20, 4, 8, 6, 11, 15 })
            await writer.Tracking.SetStatusAsync(id, AnimeTrackingStatus.PlanToWatch);
        await SetAsync(20, Work(20) with { Title = "离线可用" }, -29);
        await SetAsync(4, Work(4), -31);
        await SetAsync(8, Work(88), 1);
        await SetAsync(6, Work(6) with { Title = " " }, 1);
        await writer.Cache.SetCacheAsync("mobile:shelf:11", "{", TimeSpan.FromDays(1));
        var library = await MobileLibrary.OpenAsync(paths);
        await library.MarkAsync(Work(31) with { Title = "新标记" }, AnimeTrackingStatus.Completed);

        List<int> missing = [];
        var shelf = await library.ReadAsync(default, missing);
        Assert.Equal("离线可用", shelf.Single(r => r.Work.ID == 20).Work.Title);
        Assert.Equal("新标记", shelf.Single(r => r.Work.ID == 31).Work.Title);
        Assert.Equal(7, shelf.Count);
        Assert.Equal(shelf.Where(r => r.Work.ID is not (20 or 31)).Select(r => r.Work.ID), missing);
        var drafts = await library.ReadPlansAsync(default);
        Assert.Equal("离线可用", drafts.Single(p => p.Id == 20).Title);
        Assert.All(drafts.Where(p => p.Id != 20), p => Assert.Equal($"作品 {p.Id}", p.Title));

        Task SetAsync(int id, Anime work, int days) => writer.Cache.SetCacheAsync(
            $"mobile:shelf:{id}", System.Text.Json.JsonSerializer.Serialize(work), TimeSpan.FromDays(days));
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
        await library.SavePlanAsync(draft.Id, draft.Title, AnimePlanPriority.High, target);
        var reopened = await MobileLibrary.OpenAsync(paths);
        var saved = Assert.Single(await reopened.ReadPlansAsync(default));
        Assert.Equal((target, AnimePlanPriority.High), (saved.Date, saved.Priority));
        Assert.Equal(AnimeTrackingStatus.PlanToWatch, await reopened.Tracking.GetStatusAsync(8));
        await reopened.MarkAsync(Work(8), AnimeTrackingStatus.Completed);
        Assert.Empty(await reopened.ReadPlansAsync(default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => reopened.SavePlanAsync(8, saved.Title, saved.Priority, target));
    }

    [Fact]
    public async Task ReminderForACompletedPlanDoesNotReachTheSystemScheduler()
    {
        using var paths = new MockAppDataPaths();
        var library = await MobileLibrary.OpenAsync(paths);
        await library.MarkAsync(Work(8), AnimeTrackingStatus.PlanToWatch);
        await library.SavePlanAsync(8, "补番", AnimePlanPriority.Normal, null);
        await library.MarkAsync(Work(8), AnimeTrackingStatus.Completed);

        var scheduled = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            library.AddLocalReminderAsync(8, DateTimeOffset.UtcNow.AddHours(1), _ => scheduled = true));
        Assert.False(scheduled);
        Assert.Empty(await library.Plans.GetRemindersAsync(8, PlanReminderState.Pending));
    }

    [Fact]
    public async Task ReminderRejectedBySystemLeavesPlanButNoPendingAlarm()
    {
        using var paths = new MockAppDataPaths();
        var library = await MobileLibrary.OpenAsync(paths);
        await library.MarkAsync(Work(8), AnimeTrackingStatus.PlanToWatch);
        await library.SavePlanAsync(8, "补番", AnimePlanPriority.Normal, null);
        var future = DateTimeOffset.UtcNow.AddHours(1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => library.AddLocalReminderAsync(8, future, _ => throw new InvalidOperationException()));
        Assert.Empty(await library.Plans.GetRemindersAsync(8, PlanReminderState.Pending));
        await library.AddLocalReminderAsync(8, future, r => Assert.Equal(future, r.ScheduledFor));
        var pending = Assert.Single(await library.Plans.GetRemindersAsync(8, PlanReminderState.Pending));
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
        Assert.Equal(3, Assert.Single(await reopened.ArchiveQueries.LoadEntriesAsync(41)).EpisodeNumber);
        var stats = await reopened.ArchiveQueries.LoadStatisticsAsync();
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
        var page = System.Xml.Linq.XDocument.Load(Path.Combine(TestBuild.RepositoryRoot, "AniMeido.Mobile", "MobileShell.xaml"));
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
    public void OpeningFromMissingArtworkUsesACenteredCardWithPositiveDimensions()
    {
        Assert.Equal(new PosterCard(120, 240, 160, 320), PosterCard.Open(null, 400, 800));
        Assert.Equal(new PosterCard(0, 0, 1, 1), PosterCard.Open(new(12, 34, 0, 90), 0, 0));
    }

    [Fact]
    public void ReturnToCardUsesUniformScaleAndFallsBackWhenTheLiveCardWasRecycled()
    {
        var opening = new PosterCard(196, 230, 168, 252);
        Assert.Equal(opening, PosterCard.Open(opening, 400, 800));
        Assert.Equal((1d, 196d, 230d), opening.ReturnTarget(null, 168));
        Assert.Equal((1d, 196d, 230d), opening.ReturnTarget(new(10, 20, 150, 0), 168));
        Assert.Equal((.75, 16d, 110d), opening.ReturnTarget(new(16, 110, 126, 200), 168));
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
    public void Discovery_HidesBlockedWorksWithoutRemovingThemFromTheShelfOrCachedSearch()
    {
        var hits = new PosterItems();
        hits.Append([Work(2), Work(1)]);
        var marks = new Dictionary<int, AnimeTrackingStatus>
        {
            [2] = AnimeTrackingStatus.Blocked,
            [1] = AnimeTrackingStatus.Blocked,
            [3] = AnimeTrackingStatus.NotInterested,
        };
        Assert.Empty(PosterItems.ForDiscovery(hits, marks));
        hits.Append([Work(1), Work(3), Work(4)]);
        Assert.Equal([3, 4], PosterItems.ForDiscovery(hits, marks).Select(w => w.ID));
        Assert.Equal([2, 1], hits.FilterByStatus(AnimeTrackingStatus.Blocked, marks).Select(w => w.ID));

        marks.Remove(2);
        marks[4] = AnimeTrackingStatus.Blocked;
        Assert.Equal([2, 3], PosterItems.ForDiscovery(hits, marks).Select(w => w.ID));
        Assert.Equal([2, 1, 3, 4], hits.Select(w => w.ID));
    }

    [Fact]
    public void Discovery_CalendarExcludesBlockedWorksOnTheSameBroadcastDay()
    {
        var monday = new DateOnly(2026, 11, 30);
        var marks = new Dictionary<int, AnimeTrackingStatus> { [2] = AnimeTrackingStatus.Blocked };
        var day = MobileLibrary.CalendarDay([Work(1, 1), Work(2, 1), Work(3, 2)], monday);
        Assert.Equal(1, Assert.Single(PosterItems.ForDiscovery(day, marks)).ID);
    }

    [Fact]
    public void NextPosterPage_AppendsWithoutRecreatingVisibleItems()
    {
        var posters = new PosterItems();
        var first = Work(1);
        posters.Append([first, Work(2)]);
        posters.Append([Work(2), Work(3)]);
        Assert.Same(first, posters[0]);
        Assert.Equal([1, 2, 3], posters.Select(w => w.ID));
        posters.ReplaceKnown(new Dictionary<int, Anime> { [2] = Work(2) with { Title = "资料已补全" }, [4] = Work(4) });
        posters.Append([Work(2)]);
        Assert.Equal("资料已补全", posters[1].Title);
        Assert.Equal([1, 2, 3], posters.Select(w => w.ID));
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
