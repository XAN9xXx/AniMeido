using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class ArchiveQuerySchedulingTests : IAsyncLifetime
{
    private readonly PersonalDatabaseFixture _database = new();

    public enum QueryKind
    {
        Archives,
        Statistics,
        Entries,
        Pictures,
        Review,
        Screenshots,
        Detail,
    }

    public static TheoryData<QueryKind> Queries => new(Enum.GetValues<QueryKind>());

    public Task InitializeAsync() => _database.InitializeAsync();
    public Task DisposeAsync() => _database.DisposeAsync();

    [Theory]
    [MemberData(nameof(Queries))]
    [Trait("Category", "Mechanism")]
    public async Task PublicQueryReturnsWhileSqliteIsLockedAndFinishesWithoutTheCallingContext(QueryKind kind)
    {
        var queries = new ArchiveQueryService(new ArchiveService(_database.Factory));
        await _database.AssertNonBlockingAsync(() => ReadAsync(queries, kind));
    }

    [Theory]
    [MemberData(nameof(Queries))]
    public async Task PublicQueryPreservesCancellation(QueryKind kind)
    {
        var queries = new ArchiveQueryService(new ArchiveService(_database.Factory));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => ReadAsync(queries, kind, cancellation.Token));
    }

    private static Task ReadAsync(ArchiveQueryService queries, QueryKind kind, CancellationToken ct = default)
        => kind switch
        {
            QueryKind.Archives => queries.LoadArchivesAsync(ct),
            QueryKind.Statistics => queries.LoadStatisticsAsync(ct),
            QueryKind.Entries => queries.LoadEntriesAsync(42, ct),
            QueryKind.Pictures => queries.LoadPicturesAsync(42, ct),
            QueryKind.Review => queries.LoadReviewAsync(2026, ct),
            QueryKind.Screenshots => queries.LoadScreenshotsAsync(ct),
            QueryKind.Detail => queries.LoadDetailAsync(42, ct),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
}
