using AniMeido.Contracts.Models;
using AniMeido.Contracts.Notifications;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests
{
    public class TrackingServiceTests : DbTestBase
    {
        private TrackingService CreateService()
        {
            return new TrackingService(DbFactory);
        }

        [Fact]
        public async Task SetAndGetStatus_ReturnsCorrectStatus()
        {
            await RunProductionMigrationAsync();
            var svc = CreateService();

            await svc.SetStatusAsync(1, AnimeTrackingStatus.Watching);
            var status = await svc.GetStatusAsync(1);

            Assert.Equal(AnimeTrackingStatus.Watching, status);
        }

        [Fact]
        public async Task GetStatus_NotSet_ReturnsNull()
        {
            await RunProductionMigrationAsync();
            var svc = CreateService();

            var status = await svc.GetStatusAsync(999);
            Assert.Null(status);
        }

        [Fact]
        public async Task SetStatus_OverwritesPreviousStatus()
        {
            await RunProductionMigrationAsync();
            var svc = CreateService();

            await svc.SetStatusAsync(1, AnimeTrackingStatus.Watching);
            await svc.SetStatusAsync(1, AnimeTrackingStatus.Completed);
            var status = await svc.GetStatusAsync(1);

            Assert.Equal(AnimeTrackingStatus.Completed, status);
        }

        [Fact]
        public async Task RemoveStatus_ClearsStatus()
        {
            await RunProductionMigrationAsync();
            var svc = CreateService();

            await svc.SetStatusAsync(1, AnimeTrackingStatus.Watching);
            var removed = await svc.RemoveStatusAsync(1);
            var status = await svc.GetStatusAsync(1);

            Assert.True(removed);
            Assert.Null(status);
        }

        [Fact]
        public async Task GetAnimeIdsByStatus_ReturnsOnlyMatchingIds()
        {
            await RunProductionMigrationAsync();
            var svc = CreateService();

            await svc.SetStatusAsync(1, AnimeTrackingStatus.Watching);
            await svc.SetStatusAsync(2, AnimeTrackingStatus.PlanToWatch);
            await svc.SetStatusAsync(3, AnimeTrackingStatus.Watching);

            var watchingIds = await svc.GetAnimeIdsByStatusAsync(AnimeTrackingStatus.Watching);
            var planIds = await svc.GetAnimeIdsByStatusAsync(AnimeTrackingStatus.PlanToWatch);

            Assert.Equal(2, watchingIds.Count);
            Assert.Contains(1, watchingIds);
            Assert.Contains(3, watchingIds);
            Assert.Single(planIds);
            Assert.Contains(2, planIds);
        }

        [Fact]
        public async Task GetBlockedAnimeIdsAsync_ReturnsOnlyBlockedIds()
        {
            await RunProductionMigrationAsync();
            var svc = CreateService();

            await svc.SetStatusAsync(1, AnimeTrackingStatus.Blocked);
            await svc.SetStatusAsync(2, AnimeTrackingStatus.Watching);
            await svc.SetStatusAsync(3, AnimeTrackingStatus.Blocked);

            var blockedIds = await svc.GetBlockedAnimeIdsAsync();

            Assert.Equal([1, 3], blockedIds.Order());
        }

        [Fact]
        public async Task GetAnimeIdsGroupedByStatusAsync_GroupsAllStatuses()
        {
            await RunProductionMigrationAsync();
            var svc = CreateService();

            await svc.SetStatusAsync(1, AnimeTrackingStatus.Watching);
            await svc.SetStatusAsync(2, AnimeTrackingStatus.Blocked);
            await svc.SetStatusAsync(3, AnimeTrackingStatus.Watching);

            var grouped = await svc.GetAnimeIdsGroupedByStatusAsync();

            Assert.Equal([1, 3], grouped[AnimeTrackingStatus.Watching]
                .Order());
            Assert.Equal([2], grouped[AnimeTrackingStatus.Blocked]);
            Assert.False(grouped.ContainsKey(
                AnimeTrackingStatus.PlanToWatch));
        }

        [Fact]
        public async Task GetAllTrackingAsync_ReturnsAllEntries()
        {
            await RunProductionMigrationAsync();
            var svc = CreateService();

            await svc.SetStatusAsync(1, AnimeTrackingStatus.Watching);
            await svc.SetStatusAsync(2, AnimeTrackingStatus.Completed);

            var all = await svc.GetAllTrackingAsync();
            Assert.Equal(2, all.Count);
            Assert.Contains(all, t => t.AnimeId == 1 && t.Status == AnimeTrackingStatus.Watching);
            Assert.Contains(all, t => t.AnimeId == 2 && t.Status == AnimeTrackingStatus.Completed);
        }

        [Fact]
        public async Task RemoveStatus_NonExistent_DoesNotThrow()
        {
            await RunProductionMigrationAsync();
            var svc = CreateService();

            var removed = await svc.RemoveStatusAsync(999);

            Assert.False(removed);
        }

        [Fact]
        public async Task SetStatus_MultipleTimes_DoesNotCorrupt()
        {
            await RunProductionMigrationAsync();
            var svc = CreateService();

            for (int i = 0; i < 10; i++)
            {
                await svc.SetStatusAsync(1, AnimeTrackingStatus.Watching);
                await svc.SetStatusAsync(1, AnimeTrackingStatus.PlanToWatch);
            }

            var status = await svc.GetStatusAsync(1);
            Assert.Equal(AnimeTrackingStatus.PlanToWatch, status);
        }

        [Fact]
        public async Task AllEightStatuses_AreStoredAndRetrieved()
        {
            await RunProductionMigrationAsync();
            var svc = CreateService();

            var allStatuses = Enum.GetValues<AnimeTrackingStatus>()
                .Where(s => s != AnimeTrackingStatus.None).ToList();

            int id = 1;
            foreach (var status in allStatuses)
            {
                await svc.SetStatusAsync(id++, status);
            }

            id = 1;
            foreach (var status in allStatuses)
            {
                var result = await svc.GetStatusAsync(id++);
                Assert.Equal(status, result);
            }
        }

        [Fact]
        public async Task ChangingAwayFromPlanToWatch_ArchivesPlanAndCancelsReminders()
        {
            await RunProductionMigrationAsync();
            var tracking = CreateService();
            var actionCenter = new ActionCenterService(DbFactory);
            await actionCenter.UpsertPlanAsync(
                42,
                "Test anime",
                AnimePlanPriority.Normal,
                null,
                0);
            await actionCenter.AddReminderAsync(new PlanReminder(
                "reminder-42",
                42,
                PlanReminderKind.Absolute,
                null,
                null,
                DateTimeOffset.Now.AddDays(1),
                DateTimeOffset.Now.AddDays(1),
                PlanReminderState.Pending,
                null,
                null));

            await tracking.SetStatusAsync(
                42,
                AnimeTrackingStatus.Completed);

            var plan = await actionCenter.GetPlanAsync(42);
            var reminders = await actionCenter.GetRemindersAsync(
                animeId: 42);
            Assert.NotNull(plan?.ArchivedAt);
            Assert.Equal(
                PlanReminderState.Cancelled,
                Assert.Single(reminders).State);
        }

        [Fact]
        public async Task SettingPlanToWatch_ReactivatesExistingArchivedPlan()
        {
            await RunProductionMigrationAsync();
            var tracking = CreateService();
            var actionCenter = new ActionCenterService(DbFactory);
            await actionCenter.UpsertPlanAsync(
                43,
                "Test anime",
                AnimePlanPriority.Normal,
                null,
                0);
            await tracking.SetStatusAsync(
                43,
                AnimeTrackingStatus.Completed);

            await tracking.SetStatusAsync(
                43,
                AnimeTrackingStatus.PlanToWatch);

            var plan = await actionCenter.GetPlanAsync(43);
            Assert.Null(plan?.ArchivedAt);
            Assert.Null(plan?.StartedAt);
        }

        [Fact]
        public async Task ChangingAwayFromPlanToWatch_CancelsSystemNotifications()
        {
            await RunProductionMigrationAsync();
            var notifications = new FakeNotificationService();
            var tracking = new TrackingService(DbFactory, notifications);

            await tracking.SetStatusAsync(
                44,
                AnimeTrackingStatus.Completed);

            Assert.Equal(["anime-plan-44"], notifications.CancelledGroups);
        }

        [Fact]
        public async Task ImportTracking_ArchivesLocalPlanAndCancelsOnlyAffectedReminders()
        {
            await RunProductionMigrationAsync();
            var notifications = new FakeNotificationService();
            var tracking = new TrackingService(DbFactory, notifications);
            var plans = new ActionCenterService(DbFactory);
            var when = DateTimeOffset.UtcNow.AddDays(1);
            foreach (var id in new[] { 44, 45 })
            {
                await tracking.SetStatusAsync(id, AnimeTrackingStatus.PlanToWatch);
                await plans.UpsertPlanAsync(id, "计划", AnimePlanPriority.Normal, null, 0);
                await plans.AddReminderAsync(new($"reminder-{id}", id, PlanReminderKind.Absolute, null, null,
                    when, when, PlanReminderState.Pending, null, null));
            }

            await new ExportService(DbFactory, tracking: tracking).ImportAsync("""
                {"schemaVersion":7,"idSpace":"animeido-public","tracking":[{"animeId":44,"status":5}]}
                """);

            Assert.NotNull((await plans.GetPlanAsync(44))!.ArchivedAt);
            Assert.Null((await plans.GetPlanAsync(45))!.ArchivedAt);
            Assert.Equal(45, Assert.Single(await plans.GetRemindersAsync(state: PlanReminderState.Pending)).AnimeId);
            Assert.Equal(["anime-plan-44"], notifications.CancelledGroups);
            Assert.Equal(2, (await tracking.GetTrackingEventsAsync()).Count);
        }

        private sealed class FakeNotificationService :
            IAppNotificationService
        {
            public bool IsSupported => true;

            public bool NotificationsEnabled => true;

            public List<string> CancelledGroups { get; } = [];

            public Task ScheduleAsync(
                AppNotificationRequest request,
                CancellationToken cancellationToken = default)
                => Task.CompletedTask;

            public Task CancelAsync(
                string group,
                string tag,
                CancellationToken cancellationToken = default)
                => Task.CompletedTask;

            public Task CancelGroupAsync(
                string group,
                CancellationToken cancellationToken = default)
            {
                CancelledGroups.Add(group);
                return Task.CompletedTask;
            }

            public IDisposable RegisterActivationHandler(
                string category,
                Func<
                    AppNotificationActivation,
                    CancellationToken,
                    Task> handler)
                => new Registration();

            public Task OpenNotificationSettingsAsync()
                => Task.CompletedTask;

            private sealed class Registration : IDisposable
            {
                public void Dispose()
                {
                }
            }
        }
    }
}
