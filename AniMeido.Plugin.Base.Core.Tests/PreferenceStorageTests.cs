using AniMeido.Contracts.Models;
using AniMeido.Mobile;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace AniMeido.Tests;

public sealed class PreferenceStorageTests : IAsyncLifetime
{
    private readonly PersonalDatabaseFixture _database = new();
    private SqliteConnectionFactory Factory => _database.Factory;
    private static readonly PreferenceHabits Habits = new(CompletionHabit.UsuallyLike, 7.5, 4);

    public Task InitializeAsync() => _database.InitializeAsync();
    public Task DisposeAsync() => _database.DisposeAsync();

    [Fact]
    public async Task MobileUpgradeFromV10KeepsTrackingAndStartsWithoutInferences()
    {
        using var paths = new MockAppDataPaths();
        using (var connection = await new SqliteConnectionFactory(paths).OpenAsync())
        {
            await PersonalDatabaseSchema.CreateInitialBusinessTablesBeforeConfigAsync(connection);
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO tracking VALUES(73, $status, '2026-12-10');
                PRAGMA user_version = 10;
                """;
            command.Parameters.AddWithValue("$status", (int)AnimeTrackingStatus.Completed);
            await command.ExecuteNonQueryAsync();
        }

        var mobile = await MobileLibrary.OpenAsync(paths);
        using var upgraded = await mobile.Database.OpenAsync();
        Assert.Equal(11, await PersonalDatabaseSchema.GetSchemaVersionAsync(upgraded));
        Assert.Equal(AnimeTrackingStatus.Completed, await mobile.Tracking.GetStatusAsync(73));
        var snapshot = await new PreferenceService(mobile.Database).ReadAsync();
        Assert.Equal(default, snapshot.Habits);
        Assert.Empty(snapshot.Works);
    }

    [Fact]
    public async Task ExplicitNeutralIsNotMissingAndExclusionCanSurviveClearingAttitude()
    {
        var service = new PreferenceService(Factory);
        await service.SetHabitsAsync(Habits);
        await service.SetWorkAsync(6, new(WorkAttitude.Neutral));
        await service.SetWorkAsync(9, new(WorkAttitude.Dislike, true));
        await service.SetWorkAsync(9, new(null, true));
        var reopened = new PreferenceService(Factory);
        var snapshot = await reopened.ReadAsync();
        Assert.Equal(Habits, snapshot.Habits);
        Assert.Equal(Habits, await reopened.GetHabitsAsync());
        Assert.Equal(new WorkPreference(WorkAttitude.Neutral), snapshot.Works[6]);
        Assert.Equal(new WorkPreference(null, true), await reopened.GetWorkAsync(9));
        Assert.Equal(default, await reopened.GetWorkAsync(17));

        await reopened.SetWorkAsync(6, default);
        await reopened.SetWorkAsync(9, default);
        await reopened.SetHabitsAsync(default);
        var cleared = await service.ReadAsync();
        Assert.Empty(cleared.Works);
        Assert.Equal(default, cleared.Habits);
    }

    [Fact]
    public async Task InvalidChoicesDoNotReplaceExistingFeedback()
    {
        var service = new PreferenceService(Factory);
        await service.SetHabitsAsync(Habits);
        await service.SetWorkAsync(1, new(WorkAttitude.Like));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => service.SetHabitsAsync(new(LikeFrom: 5, DislikeThrough: 5)));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => service.SetHabitsAsync(new(LikeFrom: 7.2)));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => service.SetWorkAsync(0, new(WorkAttitude.Neutral)));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => service.SetWorkAsync(1, new((WorkAttitude)19)));
        Assert.Equal(Habits, await service.GetHabitsAsync());
        Assert.Equal(WorkAttitude.Like, (await service.GetWorkAsync(1)).Attitude);
    }

    [Fact]
    public async Task TransactionalWritesRollbackTogether()
    {
        using var connection = await Factory.OpenAsync();
        using var tx = connection.BeginTransaction();
        await PreferenceService.SetHabitsInTransactionAsync(connection, tx, Habits, default);
        await PreferenceService.SetWorkInTransactionAsync(connection, tx, 7, new(WorkAttitude.Neutral), default);
        var pending = await PreferenceService.ReadInTransactionAsync(connection, tx, default);
        Assert.Equal(Habits, pending.Habits);
        Assert.Equal(WorkAttitude.Neutral, pending.Works[7].Attitude);
        tx.Rollback();

        var rolledBack = await new PreferenceService(Factory).ReadAsync();
        Assert.Equal(default, rolledBack.Habits);
        Assert.Empty(rolledBack.Works);
    }

    [Fact]
    public async Task MobilePortableBackupRestoresExplicitChoicesInAnotherLibrary()
    {
        using var original = new MockAppDataPaths();
        using var target = new MockAppDataPaths();
        var from = await MobileLibrary.OpenAsync(original);
        var to = await MobileLibrary.OpenAsync(target);
        var source = new PreferenceService(from.Database);
        await source.SetHabitsAsync(new(CompletionHabit.Ignore, LikeFrom: 8));
        await source.SetWorkAsync(42, new(null, true));
        var path = Path.Combine(original.RootDirectory, "profile.zip");
        await from.ExportPortableAsync(path);
        await to.RestorePortableAsync(path);
        var actual = await new PreferenceService(to.Database).ReadAsync();
        Assert.Equal(new PreferenceHabits(CompletionHabit.Ignore, LikeFrom: 8), actual.Habits);
        Assert.Equal(new WorkPreference(null, true), actual.Works[42]);
    }

    [Fact]
    public async Task ExportRestoresPreferencesAndV6StillImportsWithoutNetworkOrErasingNewFields()
    {
        var service = new PreferenceService(Factory);
        var export = new ExportService(Factory);
        await service.SetHabitsAsync(Habits);
        await service.SetWorkAsync(42, new(WorkAttitude.Neutral, true));
        var json = await export.ExportAsync();
        Assert.Equal(7, ExportService.Preview(json)!.SchemaVersion);
        await service.SetHabitsAsync(default);
        await service.SetWorkAsync(42, default);
        await export.ImportAsync(json);
        await export.ImportAsync("""
            {"schemaVersion":6, "idSpace":"animeido-public",
             "p4Tables":{"preference_habits":[],"work_preferences":[]},"tracking":[
                {"animeId":42, "status":1, "updatedAt":"2026-12-10"}]}
            """);
        Assert.Equal(AnimeTrackingStatus.Watching, await new TrackingService(Factory).GetStatusAsync(42));
        Assert.Equal(new WorkPreference(WorkAttitude.Neutral, true), await service.GetWorkAsync(42));
        Assert.Equal(Habits, await service.GetHabitsAsync());
    }

    [Theory]
    [InlineData(6, """{"work_preferences":[{"AnimeId":"42","Attitude":"1","ExcludeFromLearning":"0"}]}""")]
    [InlineData(7, """{"work_preferences":[{"AnimeId":"-4","Attitude":"0","ExcludeFromLearning":"0"}]}""")]
    [InlineData(7, """{"work_preferences":[{"AnimeId":"42","Attitude":"7","ExcludeFromLearning":"0"}]}""")]
    [InlineData(7, """{"work_preferences":[{"AnimeId":"42","Attitude":null,"ExcludeFromLearning":"2"}]}""")]
    [InlineData(7, """{"preference_habits":[{"Id":"1","Completion":"0","LikeFrom":"7","DislikeThrough":"8"}]}""")]
    [InlineData(7, """{"preference_habits":[{"Id":"1","Completion":"0"},{"Id":"1","Completion":"0"}]}""")]
    [InlineData(7, """{"preference_habits":[{"Id":"2","Completion":"0"}]}""")]
    [InlineData(7, """{"preference_habits":[{"Id":"1","Completion":"x"}]}""")]
    [InlineData(7, """{"preference_habits":[{"Id":"1","Completion":"0","LikeFrom":"7,5"}]}""")]
    public async Task InvalidPreferencesAreRejectedAtPreviewAndBeforeAnyImport(int version, string tables)
    {
        var json = $$"""
            {"schemaVersion":{{version}},"idSpace":"animeido-public","tracking":[
                {"animeId":73,"status":1,"updatedAt":"2026-12-10"}],"p4Tables":{{tables}}}
            """;
        Assert.Null(ExportService.Preview(json));
        await Assert.ThrowsAsync<InvalidDataException>(() => new ExportService(Factory).ImportAsync(json));
        Assert.Null(await new TrackingService(Factory).GetStatusAsync(73));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemapTracksPreferenceOnlyWorksAndKeepsTargetAttitudeAndEitherExclusion(bool merge)
    {
        using (var connection = await Factory.OpenAsync())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                INSERT INTO legacy_anime_refs(LocalId,LegacyBangumiId,Reason,RecordedAt)
                VALUES(-7,7,'not_found','2026-12-10');
                """;
            await command.ExecuteNonQueryAsync();
        }
        var service = new PreferenceService(Factory);
        await service.SetWorkAsync(-7, new(WorkAttitude.Like, true));
        var remap = new PersonalIdRemapService(Factory, NullLogger<PersonalIdRemapService>.Instance);
        var pending = Assert.Single(await new PendingReviewService(Factory, remap).GetItemsAsync());
        Assert.Equal(1, pending.RecordCounts["work_preferences"]);
        Assert.True(pending.Records.HasWorkPreferences);
        if (merge)
        {
            await service.SetWorkAsync(42, new(WorkAttitude.Neutral));
            await Assert.ThrowsAsync<InvalidOperationException>(() => remap.RebindAsync(-7, 42, false));
        }

        await remap.RebindAsync(-7, 42, merge);
        Assert.Equal(new WorkPreference(merge ? WorkAttitude.Neutral : WorkAttitude.Like, true),
            Assert.Single((await service.ReadAsync()).Works).Value);
        using var check = await Factory.OpenAsync();
        Assert.Equal(42, Assert.Single(await PersonalRecordReader.ReadAnimeIdsAsync(check, null, default)));
    }
}
