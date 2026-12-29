using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class ArchiveEntryInputTests : IAsyncLifetime
{
    private static readonly DateTimeOffset OccurredAt = new(2026, 10, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly PersonalDatabaseFixture _database = new();

    public Task InitializeAsync() => _database.InitializeAsync();

    public Task DisposeAsync() => _database.DisposeAsync();

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task InvalidEpisodeCannotAppendOrChangeAnEntry(int episodeNumber)
    {
        var archive = new ArchiveService(_database.Factory);
        var original = await CreateEntryAsync(archive);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("episodeNumber", () =>
            archive.AddEntryAsync(42, OccurredAt, episodeNumber, "不应追加"));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("episodeNumber", () =>
            archive.UpdateEntryAsync(original.EntryId, OccurredAt.AddDays(1), episodeNumber, "不应覆盖"));
        Assert.Equal(original, Assert.Single(await archive.GetEntriesAsync(42)));
    }

    [Fact]
    public async Task BlankEditDoesNotEraseAnExistingEntry()
    {
        var archive = new ArchiveService(_database.Factory);
        var original = await CreateEntryAsync(archive);

        await Assert.ThrowsAsync<ArgumentException>("body", () =>
            archive.UpdateEntryAsync(original.EntryId, OccurredAt.AddDays(1), 4, " \t\n"));
        Assert.Equal(original, Assert.Single(await archive.GetEntriesAsync(42)));
    }

    [Theory]
    [InlineData(0, 1, null)]
    [InlineData(2, 1, 10)]
    [InlineData(1, 1, 0)]
    [InlineData(1, 2, -1)]
    public async Task InvalidManualWatchLeavesNoHistoryOrClaimOnItsEventId(int from, int to, int? minutes)
    {
        var archive = new ArchiveService(_database.Factory);
        var item = new ManualWatchEvent("event", 42, "作品", OccurredAt, from, to, minutes, "", OccurredAt);
        await Assert.ThrowsAsync<ArgumentException>("item", () => archive.AddManualWatchEventAsync(item));
        Assert.Empty(await archive.GetWatchHistoryAsync(42));

        await archive.AddManualWatchEventAsync(item with { EpisodeFrom = 1, EpisodeTo = 1, DurationMinutes = null });
        var saved = Assert.Single(await archive.GetWatchHistoryAsync(42));
        Assert.Equal(item.EventId, saved.EventId);
        Assert.True(saved.IsManual);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(int.MaxValue)]
    public async Task UpdateEntry_OptionalAndPositiveEpisodesKeepTheExistingRange(int? episodeNumber)
    {
        var archive = new ArchiveService(_database.Factory);
        var original = await CreateEntryAsync(archive);
        var changedTime = OccurredAt.AddDays(1);

        await archive.UpdateEntryAsync(original.EntryId, changedTime, episodeNumber, "  修改后的正文  ");
        var saved = Assert.Single(await archive.GetEntriesAsync(42));

        Assert.Equal(original with
        {
            OccurredAt = changedTime,
            EpisodeNumber = episodeNumber,
            Body = "修改后的正文",
            UpdatedAt = saved.UpdatedAt,
        }, saved);
    }

    private static async Task<ArchiveEntry> CreateEntryAsync(ArchiveService archive)
    {
        await archive.UpsertArchiveAsync(42, "已有档案", 8.5, "保留摘要");
        await archive.AddEntryAsync(42, OccurredAt, 3, "原始正文");
        return Assert.Single(await archive.GetEntriesAsync(42));
    }
}
