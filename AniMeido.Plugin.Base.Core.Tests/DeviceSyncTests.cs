using AniMeido.Contracts.Models;
using AniMeido.Contracts.Notifications;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using System.Net;
using System.Net.Http.Json;

namespace AniMeido.Tests;

public class DeviceSyncTests
{
    [Theory]
    [InlineData(9, 8, 8, 4, SyncField.DislikeThrough, 9)]
    [InlineData(8, 4, 9, 8, SyncField.DislikeThrough, 9)]
    [InlineData(3, 2, 7, 3, SyncField.LikeFrom, 2)]
    [InlineData(7, 3, 3, 2, SyncField.LikeFrom, 2)]
    public void Preview_OnlyFlagsTheThresholdThatCanChangeAfterThreeWayMerge(
        double localLike, double localDislike, double remoteLike, double remoteDislike, SyncField conflict, double automatic)
    {
        static SyncLibrary Library(double like, double dislike) => new(
            new(), new(new(CompletionHabit.Reference, like, dislike), new Dictionary<int, WorkPreference>()));
        var local = Library(localLike, localDislike);
        var plan = SyncMergePlan.Preview(Library(8, 3), local, Library(remoteLike, remoteDislike));
        var rows = plan.Rows;
        Assert.Equal(conflict, Assert.Single(rows, row => row.Conflict).Field);
        Assert.Equal(automatic, Assert.Single(rows, row => !row.Conflict).Proposed);
        foreach (bool remote in new[] { false, true })
            plan.Resolve(new() { [(0, conflict)] = remote }).Profile.Habits.Validate();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingRemoteHabits_AreNotTreatedAsAClear(bool sendEmptyObject)
    {
        using var paths = new MockAppDataPaths();
        var db = (await Mobile.MobileLibrary.OpenAsync(paths)).Database;
        await new PreferenceService(db).SetHabitsAsync(new(CompletionHabit.UsuallyLike, 8, 3));
        var profile = new Dictionary<string, object> { ["works"] = new { } };
        if (sendEmptyObject) profile["habits"] = new { };
        var handler = new Receiver(new { space = Guid.NewGuid().ToString("N"), revision = 1, protocol = 2, works = new { }, profile });
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1/") };
        await Assert.ThrowsAsync<InvalidDataException>(() => DeviceSyncClient.PreviewAsync(client, db, paths.RootDirectory));
        Assert.Equal([HttpMethod.Get], handler.Requests);
    }

    [Fact]
    public async Task NearlyHalfPointRemoteRatingIsRejectedBeforeConfirmation()
    {
        using var paths = new MockAppDataPaths();
        var db = (await Mobile.MobileLibrary.OpenAsync(paths)).Database;
        var handler = new Receiver(new
        {
            space = Guid.NewGuid().ToString("N"), revision = 1, protocol = 2,
            works = new Dictionary<int, SyncWork> { [7] = new(null, 7.50001) },
            profile = new PreferenceSnapshot(default, new Dictionary<int, WorkPreference>())
        });
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1/") };
        await Assert.ThrowsAsync<InvalidDataException>(() => DeviceSyncClient.PreviewAsync(client, db, paths.RootDirectory));
        Assert.Equal([HttpMethod.Get], handler.Requests);
    }

    [Fact]
    public async Task MissingEitherWorkChoiceCannotMeanResetTheOtherDevice()
    {
        using var paths = new MockAppDataPaths();
        var db = (await Mobile.MobileLibrary.OpenAsync(paths)).Database;
        var preferences = new PreferenceService(db);
        await preferences.SetWorkAsync(7, new(WorkAttitude.Dislike, true));
        foreach (var incomplete in new object[] { new { attitude = 1 }, new { excludeFromLearning = true } })
        {
            var profile = new { habits = new PreferenceHabits(), works = new Dictionary<int, object> { [7] = incomplete } };
            var handler = new Receiver(new { space = Guid.NewGuid().ToString("N"), revision = 1, protocol = 2, works = new { }, profile });
            using var client = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1/") };
            await Assert.ThrowsAsync<InvalidDataException>(() => DeviceSyncClient.PreviewAsync(client, db, paths.RootDirectory));
            Assert.Equal([HttpMethod.Get], handler.Requests);
            Assert.Equal(new WorkPreference(WorkAttitude.Dislike, true), await preferences.GetWorkAsync(7));
        }
    }

    [Fact]
    public async Task ReceiverBodyLimit_ReportsCapacityWithoutApplyingThePreview()
    {
        using var paths = new MockAppDataPaths();
        var db = (await Mobile.MobileLibrary.OpenAsync(paths)).Database;
        var handler = new Receiver(new
        {
            space = Guid.NewGuid().ToString("N"), revision = 1, protocol = 2, works = new { },
            profile = new PreferenceSnapshot(new(CompletionHabit.Ignore), new Dictionary<int, WorkPreference>())
        }, HttpStatusCode.RequestEntityTooLarge);
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1/") };
        var preview = await DeviceSyncClient.PreviewAsync(client, db, paths.RootDirectory);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DeviceSyncClient.ConfirmAsync(client, db, preview, new()));
        Assert.Contains("1 MiB", ex.Message);
        Assert.Equal(default, await new PreferenceService(db).GetHabitsAsync());
        Assert.Equal([HttpMethod.Get, HttpMethod.Post], handler.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MergedStateOverLimit_StopsBeforePosting(bool preferences)
    {
        using var paths = new MockAppDataPaths();
        var db = (await Mobile.MobileLibrary.OpenAsync(paths)).Database;
        var ids = Enumerable.Range(1, 10000);
        if (preferences) await new PreferenceService(db).SetWorkAsync(10001, new(WorkAttitude.Like));
        else await new ArchiveService(db).SetPersonalRatingAsync(10001, "本机作品", 8);
        var handler = new Receiver(new
        {
            space = Guid.NewGuid().ToString("N"), revision = 1, protocol = 2,
            works = preferences ? new Dictionary<int, SyncWork>() : ids.ToDictionary(id => id, _ => new SyncWork(1, null)),
            profile = new PreferenceSnapshot(default, preferences
                ? ids.ToDictionary(id => id, _ => new WorkPreference(WorkAttitude.Neutral)) : new Dictionary<int, WorkPreference>())
        }, HttpStatusCode.BadRequest);
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1/") };
        var preview = await DeviceSyncClient.PreviewAsync(client, db, paths.RootDirectory);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DeviceSyncClient.ConfirmAsync(client, db, preview, new()));
        Assert.Contains("10000", ex.Message);
        Assert.Equal([HttpMethod.Get], handler.Requests);
    }

    [Fact]
    public async Task LegacyReceiver_DoesNotAcceptAnInvisiblePreferenceUpload()
    {
        using var paths = new MockAppDataPaths();
        var db = (await Mobile.MobileLibrary.OpenAsync(paths)).Database;
        await new PreferenceService(db).SetWorkAsync(1, new(WorkAttitude.Neutral));
        var handler = new Receiver(new { space = Guid.NewGuid().ToString("N"), revision = 0, works = new { } });
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1/") };
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DeviceSyncClient.PreviewAsync(client, db, paths.RootDirectory));
        Assert.Contains("升级", ex.Message);
        Assert.Equal([HttpMethod.Get], handler.Requests);
    }

    [Fact]
    public async Task FirstPreferenceSync_UsesLegacyBaselineAndDetectsHabitChangesBeforePosting()
    {
        using var paths = new MockAppDataPaths();
        var db = (await Mobile.MobileLibrary.OpenAsync(paths)).Database;
        var space = Guid.NewGuid().ToString("N");
        var baseline = Path.Combine(paths.RootDirectory, space + ".json");
        await File.WriteAllTextAsync(baseline, """{"7":{"Mark":null,"Rating":8.5}}""");
        var handler = new Receiver(new
        {
            space, revision = 1, protocol = 2, works = new Dictionary<int, SyncWork> { [7] = new(null, 8.5) },
            profile = new PreferenceSnapshot(default, new Dictionary<int, WorkPreference>())
        });
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1/") };
        var preview = await DeviceSyncClient.PreviewAsync(client, db, paths.RootDirectory);
        Assert.Null(Assert.Single(preview.Rows).Proposed);
        await new PreferenceService(db).SetHabitsAsync(new(CompletionHabit.Ignore));
        await Assert.ThrowsAsync<InvalidOperationException>(() => DeviceSyncClient.ConfirmAsync(client, db, preview, new()));
        Assert.Equal([HttpMethod.Get], handler.Requests);
    }

    [Fact]
    public async Task Confirm_CancelsOnlyPlansLeftByTheCommittedSync()
    {
        using var paths = new MockAppDataPaths();
        var db = (await Mobile.MobileLibrary.OpenAsync(paths)).Database;
        var notifications = new PlanNotifications();
        var tracking = new TrackingService(db, notifications);
        var plans = new ActionCenterService(db);
        var when = DateTimeOffset.Now.AddDays(2);
        foreach (var id in new[] { 1, 2, 3 })
        {
            await tracking.SetStatusAsync(id, AnimeTrackingStatus.PlanToWatch);
            await plans.UpsertPlanAsync(id, $"作品 {id}", AnimePlanPriority.Normal, null, 0);
            await plans.AddReminderAsync(new($"reminder-{id}", id, PlanReminderKind.Absolute, null, null,
                when, when, PlanReminderState.Pending, null, null));
        }

        var space = Guid.NewGuid().ToString("N");
        await File.WriteAllTextAsync(Path.Combine(paths.RootDirectory, space + ".json"),
            System.Text.Json.JsonSerializer.Serialize(await DeviceSync.ReadAsync(db)));
        var handler = new Receiver(new
        {
            space, revision = 1, protocol = 2,
            works = new Dictionary<int, SyncWork> { [1] = new(5, null), [3] = new(2, 8.5), [4] = new(1, null) },
            profile = new PreferenceSnapshot(default, new Dictionary<int, WorkPreference>())
        });
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1/") };
        var preview = await DeviceSyncClient.PreviewAsync(client, db, paths.RootDirectory);
        handler.BeforeReply = () => tracking.SetStatusAsync(9, AnimeTrackingStatus.PlanToWatch);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DeviceSyncClient.ConfirmAsync(client, db, preview, new(), tracking: tracking));
        Assert.Empty(notifications.Cancelled);
        Assert.Equal(3, (await plans.GetRemindersAsync(state: PlanReminderState.Pending)).Count);

        handler.BeforeReply = null;
        preview = await DeviceSyncClient.PreviewAsync(client, db, paths.RootDirectory);
        await DeviceSyncClient.ConfirmAsync(client, db, preview, new(), tracking: tracking);
        Assert.Equal(3, Assert.Single(await plans.GetRemindersAsync(state: PlanReminderState.Pending)).AnimeId);
        Assert.Equal(["anime-plan-1", "anime-plan-2"], notifications.Cancelled.Order());
    }

    [Fact]
    public async Task Confirm_ShutdownWaitsForInFlightUploadAndLocalBaseline()
    {
        using var paths = new MockAppDataPaths();
        var db = (await Mobile.MobileLibrary.OpenAsync(paths)).Database;
        var handler = new Receiver(new
        {
            space = Guid.NewGuid().ToString("N"), revision = 1, protocol = 2,
            works = new Dictionary<int, SyncWork> { [7] = new(1, null) },
            profile = new PreferenceSnapshot(default, new Dictionary<int, WorkPreference>())
        });
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1/") };
        var preview = await DeviceSyncClient.PreviewAsync(client, db, paths.RootDirectory);
        var posted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.BeforeReply = () => { posted.SetResult(); return resume.Task; };
        var sync = DeviceSyncClient.ConfirmAsync(client, db, preview, new());
        await posted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var stopping = db.StopAsync();
        var stoppedDuringUpload = stopping.IsCompleted;
        resume.SetResult();
        var error = await Record.ExceptionAsync(() => sync);
        Assert.False(stoppedDuringUpload);
        Assert.Null(error);
        await stopping.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(File.Exists(preview.HistoryFile));
        Assert.Equal(new SyncWork(1, null), (await DeviceSync.ReadAsync(new(paths)))[7]);
    }

    private sealed class PlanNotifications : IAppNotificationService
    {
        public List<string> Cancelled { get; } = [];
        public bool IsSupported => true;
        public bool NotificationsEnabled => true;

        public Task CancelGroupAsync(string group, CancellationToken cancellationToken = default)
        {
            Cancelled.Add(group);
            return Task.CompletedTask;
        }

        public Task CancelAsync(string group, string tag, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task ScheduleAsync(AppNotificationRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IDisposable RegisterActivationHandler(string category, Func<AppNotificationActivation, CancellationToken, Task> handler)
            => throw new NotSupportedException();
        public Task OpenNotificationSettingsAsync() => throw new NotSupportedException();
    }

    private sealed class Receiver(object response, HttpStatusCode postStatus = HttpStatusCode.OK) : HttpMessageHandler
    {
        public List<HttpMethod> Requests { get; } = [];
        public Func<Task>? BeforeReply { get; set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.Method);
            if (request.Method == HttpMethod.Post && BeforeReply is { } before) await before();
            var status = request.Method == HttpMethod.Post ? postStatus : HttpStatusCode.OK;
            return new HttpResponseMessage(status) { Content = JsonContent.Create(response) };
        }
    }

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
    public void PreviewAndResolve_SeparateClearingAnAttitudeFromOptingOutOfLearning()
    {
        var baseline = Library(new(WorkAttitude.Like, false));
        var local = Library(new(null, false));
        var remote = Library(new(WorkAttitude.Like, true));

        var plan = SyncMergePlan.Preview(baseline, local, remote);
        var rows = plan.Rows;
        Assert.All(rows, row => Assert.False(row.Conflict));
        var combined = plan.Resolve(new());
        Assert.Equal(new WorkPreference(null, true), combined.Profile.Works[7]);
        Assert.Empty(combined.Works);

        var reverse = SyncMergePlan.Preview(baseline, remote, local);
        var reversed = reverse.Resolve(new());
        Assert.Equal(combined.Profile.Works[7], reversed.Profile.Works[7]);
        var clear = SyncMergePlan.Preview(remote, combined, baseline);
        Assert.Empty(clear.Resolve(new()).Profile.Works);
        Assert.Equal(new WorkPreference(WorkAttitude.Like, true), remote.Profile.Works[7]);

        static SyncLibrary Library(WorkPreference choice) =>
            new([], new(default, choice == default
                ? new Dictionary<int, WorkPreference>()
                : new Dictionary<int, WorkPreference> { [7] = choice }));
    }

    [Fact]
    public void ConflictingFieldsUseIndependentChoicesAndKeepAnExplicitNeutralAttitude()
    {
        var baseline = Library(1, 6, WorkAttitude.Like);
        var local = Library(2, 8.5, WorkAttitude.Neutral);
        var remote = Library(5, 9, WorkAttitude.Dislike);
        var plan = SyncMergePlan.Preview(baseline, local, remote);
        var rows = plan.Rows;

        Assert.Equal([SyncField.Mark, SyncField.Rating, SyncField.Attitude], rows.Select(row => row.Field));
        Assert.All(rows, row => Assert.True(row.Conflict));
        Dictionary<(int, SyncField), bool> choices = new()
        {
            [(7, SyncField.Mark)] = true,
            [(7, SyncField.Rating)] = false,
        };
        Assert.Throws<InvalidOperationException>(() => plan.Resolve(choices));
        choices[(7, SyncField.Attitude)] = false;

        var result = plan.Resolve(choices);
        Assert.Equal(new SyncWork(5, 8.5), result.Works[7]);
        Assert.Equal(WorkAttitude.Neutral, result.Profile.Works[7].Attitude);
        Assert.Equal(new SyncWork(2, 8.5), local.Works[7]);
        Assert.Empty(SyncMergePlan.Preview(baseline, result, result).Rows);

        static SyncLibrary Library(int mark, double rating, WorkAttitude attitude) =>
            new(new() { [7] = new(mark, rating) },
                new(default, new Dictionary<int, WorkPreference> { [7] = new(attitude) }));
    }

    [Theory]
    [InlineData(false, false, 5, 3)]
    [InlineData(true, true, 8, 6)]
    [InlineData(true, false, 8, 3)]
    [InlineData(false, true, null, null)]
    public void CrossDeviceThresholdsRejectOnlyTheOverlappingCombination(
        bool remoteLike, bool remoteDislike, int? expectedLike, int? expectedDislike)
    {
        var local = Library(5, 3);
        var plan = SyncMergePlan.Preview(Library(8, 3), local, Library(8, 6));
        var rows = plan.Rows;
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.True(row.IsHabit && row.Conflict));
        Dictionary<(int, SyncField), bool> choices = new()
        {
            [(0, SyncField.LikeFrom)] = remoteLike,
            [(0, SyncField.DislikeThrough)] = remoteDislike,
        };

        if (expectedLike is null)
            Assert.Throws<InvalidOperationException>(() => plan.Resolve(choices));
        else
            Assert.Equal(new PreferenceHabits(CompletionHabit.Reference, expectedLike, expectedDislike),
                plan.Resolve(choices).Profile.Habits);

        static SyncLibrary Library(int like, int dislike) =>
            new([], new(new(CompletionHabit.Reference, like, dislike), new Dictionary<int, WorkPreference>()));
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
