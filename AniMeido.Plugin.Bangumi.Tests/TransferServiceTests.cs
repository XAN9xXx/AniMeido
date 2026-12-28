using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AniMeido.Contracts.Models;
using AniMeido.Contracts.PersonalAnime;
using Xunit;

namespace AniMeido.Plugin.Bangumi;
public class TransferServiceTests
{
    [Fact]
    public async Task ImportPageAdvancesByEveryRemoteItemEvenWhenSomeAreUnmapped()
    {
        using var f = new Fixture();
        var page = await f.Service.PageAsync(true, f.Tokens, "me", 12, default);

        Assert.Equal(new TransferRow(5, 17, "条目 17", null), Assert.Single(page.Rows));
        Assert.Equal(1, page.Skipped);
        Assert.Equal(14, page.Next);
    }

    [Fact]
    public async Task PushPageAdvancesPastFilteredTailAndKeepsLocalTitleWhenMetadataIsMissing()
    {
        using var f = new Fixture();
        f.Gateway.Selection = Enumerable.Range(5, 24).Select(id => new PersonalAnimeSelectionItem(
            id, "本地标题", id == 5 ? AnimeTrackingStatus.Watching : AnimeTrackingStatus.Blocked,
            false, false, null, DateTimeOffset.UnixEpoch)).ToArray();

        var page = await f.Service.PageAsync(false, f.Tokens, "me", 4, default);

        Assert.Equal(new TransferRow(5, 17, "本地标题", new DateOnly(2026, 1, 1)), Assert.Single(page.Rows));
        Assert.Equal(23, page.Skipped);
        Assert.Equal(28, page.Next);
        Assert.Equal(4, f.Gateway.LastQuery?.AfterTrackingId);
        Assert.Equal(24, f.Gateway.LastQuery?.Limit);
    }

    [Theory]
    [InlineData(4, 1)]
    [InlineData(5, 25)]
    public async Task PushPageRejectsRepeatedCursorOrOversizedSelectionBeforeLookup(int start, int count)
    {
        using var f = new Fixture();
        f.Gateway.Selection = Enumerable.Range(start, count).Select(id => new PersonalAnimeSelectionItem(
            id, "本地标题", AnimeTrackingStatus.Watching, false, false, null, DateTimeOffset.UnixEpoch)).ToArray();

        await Assert.ThrowsAsync<InvalidDataException>(() => f.Service.PageAsync(false, f.Tokens, "me", 4, default));

        Assert.Equal(0, f.Requests);
    }

    [Fact]
    public async Task EmptyChoicesRequireNoTransferOrRevalidation()
    {
        using var f = new Fixture();
        var preview = await f.PreviewAsync();
        var requests = f.Requests;

        await f.Service.ApplyAsync(false, f.Tokens, "me", preview, new(false, false, null, null), default);
        await f.Service.ApplyEpisodesAsync(f.Tokens, "me", preview, 4, 0, [], default);

        Assert.Equal(requests, f.Requests);
        Assert.Empty(f.Gateway.Applied);
        Assert.Empty(f.Book.Pending);
        Assert.Null(f.Book.Find(5, 17));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LosingMappingAfterPreviewBlocksBothDirections(bool import)
    {
        using var f = new Fixture();
        var preview = await f.PreviewAsync();
        f.MappingAvailable = false;

        await Assert.ThrowsAsync<PreviewChangedException>(() => f.Service.ApplyAsync(
            import, f.Tokens, "me", preview, new(true, true, AnimeTrackingStatus.Watching, 2), default));

        Assert.Empty(f.Writes);
        Assert.Empty(f.Gateway.Applied);
        Assert.Empty(f.Book.Pending);
        Assert.Null(f.Book.Find(5, 17));
    }

    [Fact]
    public async Task PreviewIsReadOnlyAndChangedRemoteCannotBeOverwritten()
    {
        using var f = new Fixture();
        var preview = await f.PreviewAsync();
        Assert.Empty(f.Writes);

        f.Rate = 7;
        await Assert.ThrowsAsync<PreviewChangedException>(() => f.PushAsync(preview));

        Assert.Empty(f.Writes);
        Assert.Empty(f.Book.Pending);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PushCreatesPrivateCollectionButDoesNotChangePrivacyOnEdit(bool create)
    {
        using var f = new Fixture { Missing = create };
        var preview = await f.PreviewAsync();
        Assert.Equal(create, preview.Remote is null);

        await f.PushAsync(preview);

        var write = Assert.Single(f.Writes);
        Assert.Equal(create ? HttpMethod.Post : HttpMethod.Patch, write.Method);
        Assert.Equal("/v0/users/-/collections/17", write.Path);
        var expected = create
            ? JsonSerializer.SerializeToElement(new { type = 2, rate = 9, @private = true })
            : JsonSerializer.SerializeToElement(new { type = 2, rate = 9 });
        Assert.True(JsonElement.DeepEquals(expected, write.Body), write.Body.ToString());

        var saved = new SyncBook(f.Dir, 123);
        Assert.Empty(saved.Pending);
        Assert.Equal(new SyncStamp(17, preview.Local, 2, 9, ProjectedType: 2), saved.Find(5, 17));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(AnimeTrackingStatus.Blocked)]
    [InlineData(AnimeTrackingStatus.NotInterested)]
    [InlineData((AnimeTrackingStatus)999)]
    public async Task InvalidImportTargetDoesNotStartAnyWrite(AnimeTrackingStatus? target)
    {
        using var fixture = new Fixture();
        var preview = await fixture.Service.PreviewAsync(fixture.Tokens, "me", fixture.Row, default);

        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Service.ApplyAsync(
            true, fixture.Tokens, "me", preview, new(true, true, target, null), default));

        Assert.Empty(fixture.Gateway.Applied);
        Assert.Empty(fixture.Writes);
        Assert.Empty(fixture.Book.Pending);
        Assert.Null(fixture.Book.Find(fixture.Row.Id, fixture.Row.Subject));
    }

    [Fact]
    public async Task ImportOnlyApprovedScoreLeavesExistingTrackingAndDoesNotWriteRemote()
    {
        using var f = new Fixture();
        var preview = await f.PreviewAsync();

        await f.Service.ApplyAsync(true, f.Tokens, "me", preview, new(false, true, null, null), default);

        var change = Assert.Single(f.Gateway.Applied);
        Assert.Equal(PersonalAnimeChangeKind.SetPersonalRating, change.Kind);
        Assert.Equal(8, change.Rating);
        Assert.Empty(f.Writes);
        Assert.Equal(new LocalMark(AnimeTrackingStatus.Completed, 8), f.Book.Find(5, 17)!.Local);
    }

    [Fact]
    public async Task ImportCarriesTheConfirmedOldValueForEachChange()
    {
        using var f = new Fixture();
        var preview = await f.PreviewAsync();
        await f.Service.ApplyAsync(true, f.Tokens, "me", preview,
            new(true, true, AnimeTrackingStatus.Watching, null), default);

        var changes = f.Gateway.Applied.Select(change => JsonSerializer.SerializeToElement(change)).ToArray();
        Assert.Equal(2, changes.Length);
        Assert.Equal((int)AnimeTrackingStatus.Completed, changes[0].GetProperty("Expected").GetProperty("TrackingStatus").GetInt32());
        Assert.Equal(8.5, changes[1].GetProperty("Expected").GetProperty("Rating").GetDouble());
    }

    [Fact]
    public async Task RejectedStaleImportDoesNotLeaveAnUnconfirmedWriteOrAdvanceBaseline()
    {
        using var f = new Fixture();
        var preview = await f.PreviewAsync();
        f.Gateway.PreviewChanged = true;

        await Assert.ThrowsAsync<PreviewChangedException>(() =>
            f.Service.ApplyAsync(true, f.Tokens, "me", preview, new(false, true, null, null), default));

        Assert.Empty(f.Book.Pending);
        Assert.Null(f.Book.Find(5, 17));
    }

    [Fact]
    public async Task PartialImportKeepsPendingWithoutAdvancingEitherField()
    {
        using var f = new Fixture();
        var baseline = new SyncStamp(17, new(AnimeTrackingStatus.Following, 6), 1, 6);
        f.Book.Put(5, baseline);
        var preview = await f.PreviewAsync();
        f.Gateway.MaxApplied = 1;

        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.ApplyAsync(
            true, f.Tokens, "me", preview, new(true, true, AnimeTrackingStatus.Watching, null), default));

        Assert.Equal(PersonalAnimeChangeKind.SetTrackingStatus, Assert.Single(f.Gateway.Applied).Kind);
        var saved = new SyncBook(f.Dir, 123);
        Assert.Equal(5, Assert.Single(saved.Pending).Id);
        Assert.Equal(baseline, saved.Find(5, 17));
        Assert.Empty(f.Writes);
    }

    [Fact]
    public async Task ScoreOnlyImportKeepsPreAirProjectionForNextPush()
    {
        using var f = new Fixture();
        f.Gateway.Status = AnimeTrackingStatus.Watching;
        var beforeAir = f.Row with { Air = DateOnly.MaxValue };
        var push = await f.Service.PreviewAsync(f.Tokens, "me", beforeAir, default);
        await f.Service.ApplyAsync(false, f.Tokens, "me", push, new(true, true, null, 1), default);
        Assert.Equal(1, f.Book.Find(5, 17)!.ProjectedType);

        // 导入列表只有远端条目信息，不携带开播日期。
        f.Type = 1;
        var import = await f.Service.PreviewAsync(f.Tokens, "me", f.Row with { Air = null }, default);
        await f.Service.ApplyAsync(true, f.Tokens, "me", import, new(false, true, null, null), default);

        var saved = new SyncBook(f.Dir, 123).Find(5, 17)!;
        var afterAir = TransferRules.Push(saved.Local, 3, saved, f.Type, f.Rate);
        Assert.True(afterAir.Status);
        Assert.False(afterAir.Conflict);
        Assert.False(afterAir.Score);
        Assert.Equal(8, saved.Local.Rating);
    }

    [Fact]
    public async Task StatusOnlyImportKeepsOutstandingScoreChange()
    {
        using var f = new Fixture();
        f.Book.Put(5, new SyncStamp(17, new(AnimeTrackingStatus.Completed, 7), 2, 7));
        var import = await f.Service.PreviewAsync(f.Tokens, "me", f.Row with { Air = null }, default);
        await f.Service.ApplyAsync(true, f.Tokens, "me", import, new(true, false, AnimeTrackingStatus.PlanToWatch, null), default);

        var saved = f.Book.Find(5, 17)!;
        var push = TransferRules.Push(import.Local with { Status = AnimeTrackingStatus.PlanToWatch }, 3, saved, f.Type, f.Rate);
        Assert.False(push.Status);
        Assert.True(push.Score);
        Assert.True(push.Conflict);
    }

    [Fact]
    public async Task UnknownWriteOutcomeIsRecordedBeforeSendAndNeverAutomaticallyReplayed()
    {
        using var f = new Fixture { DropReply = true };
        var preview = await f.PreviewAsync();

        await Assert.ThrowsAsync<HttpRequestException>(() => f.PushAsync(preview));

        var atSend = Assert.Single(Assert.Single(f.Writes).Pending);
        Assert.Equal(17, atSend.Subject);
        Assert.Equal(atSend, Assert.Single(new SyncBook(f.Dir, 123).Pending));
        Assert.Empty(new SyncBook(f.Dir, 987).Pending);

        var retry = await f.PreviewAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.PushAsync(retry));
        Assert.Single(f.Writes);
    }

    [Fact]
    public async Task ExplicitRefusalStopsWithoutPendingOrAutomaticRetry()
    {
        using var f = new Fixture { Refused = true };
        var preview = await f.PreviewAsync();

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => f.PushAsync(preview));

        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
        Assert.Empty(f.Book.Pending);
        Assert.Null(f.Book.Find(5, 17));
        Assert.Single(f.Writes);
    }

    [Fact]
    public async Task EpisodeProgressIsRecheckedBeforeSaving()
    {
        using var f = new Fixture();
        var preview = await f.PreviewAsync();
        var count = await f.Service.ProgressAsync(f.Row, default);
        f.Gateway.CurrentEpisode++;

        await Assert.ThrowsAsync<PreviewChangedException>(() => f.Service.ApplyEpisodesAsync(
            f.Tokens, "me", preview, count, 0, [new(411, "2", 0, 2, 0)], default));

        Assert.Empty(f.Writes);
        Assert.Empty(f.Book.Pending);
    }

    [Fact]
    public async Task EpisodePushOnlyMarksTheConfirmedEpisode()
    {
        using var f = new Fixture();
        var preview = await f.PreviewAsync();
        var count = await f.Service.ProgressAsync(f.Row, default);

        await f.Service.ApplyEpisodesAsync(f.Tokens, "me", preview, count, 0, [new(411, "2", 0, 2, 0)], default);

        var write = Assert.Single(f.Writes);
        Assert.Equal(HttpMethod.Patch, write.Method);
        Assert.Equal("/v0/users/-/collections/17/episodes", write.Path);
        Assert.Equal(411, Assert.Single(write.Body.GetProperty("episode_id").EnumerateArray()).GetInt32());
        Assert.Equal(2, write.Body.GetProperty("type").GetInt32());
        Assert.Empty(f.Book.Pending);
    }

    private sealed class Fixture : HttpMessageHandler
    {
        internal readonly Tokens Tokens = new("fake", "unused", DateTimeOffset.MaxValue);
        internal readonly TransferRow Row = new(5, 17, "work", new DateOnly(2020, 1, 1));
        internal readonly FakeGateway Gateway = new();
        internal readonly SyncBook Book;
        internal readonly TransferService Service;
        internal readonly List<(HttpMethod Method, string Path, JsonElement Body, PendingTransfer[] Pending)> Writes = [];
        internal int Type = 3, Rate = 8, Requests;
        internal bool DropReply, Refused, Missing;
        internal bool MappingAvailable = true;
        internal string Dir => _dir.FullName;
        private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory();
        private readonly HttpClient _http;

        internal Fixture()
        {
            _http = new(this, false);
            Book = new(Dir, 123);
            Service = new(Gateway, new AccountClient(_http), new MappingClient(_http), Book);
        }

        internal Task<TransferPreview> PreviewAsync() => Service.PreviewAsync(Tokens, "me", Row, default);

        internal Task PushAsync(TransferPreview preview)
            => Service.ApplyAsync(false, Tokens, "me", preview, new(true, true, null, 2), default);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Requests++;
            if (req.RequestUri!.Host == "api.animeido.com")
            {
                Assert.Null(req.Headers.Authorization);
                if (!MappingAvailable)
                    return new(HttpStatusCode.OK) { Content = new StringContent("""{"items":[]}""") };
                if (req.RequestUri.AbsolutePath == "/v1/works")
                    return new(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""{"items":[{"id":5,"names":[],"firstDate":"2026-01-01"}]}"""),
                    };
                return new(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"items":[{"publicId":5,"status":"active","sourceId":"17","sourceIds":["17"]}]}"""),
                };
            }
            Assert.Equal("api.bgm.tv", req.RequestUri.Host);
            if (req.Method != HttpMethod.Get)
            {
                var body = await req.Content!.ReadFromJsonAsync<JsonElement>(ct);
                Writes.Add((req.Method, req.RequestUri.AbsolutePath, body, Book.Pending));
                if (Refused) return new(HttpStatusCode.Forbidden);
                if (DropReply) throw new HttpRequestException("reply lost");
                return new(HttpStatusCode.NoContent);
            }
            if (req.RequestUri.AbsolutePath.EndsWith("/collections", StringComparison.Ordinal))
            {
                Assert.Contains("offset=12", req.RequestUri.Query);
                return new(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"total":20,"data":[{"subject_id":17,"type":3,"rate":7},{"subject_id":18,"type":1,"rate":0}]}"""),
                };
            }
            if (req.RequestUri.AbsolutePath.EndsWith("/episodes", StringComparison.Ordinal))
                return new(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"total":1,"data":[{"type":0,"episode":{"id":411,"type":0,"sort":2}}]}"""),
                };
            if (Missing) return new(HttpStatusCode.NotFound);
            return new(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { type = Type, rate = Rate, subject_id = 17, subject_type = 2, @private = true }),
            };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _http.Dispose();
                _dir.Delete(true);
            }
            base.Dispose(disposing);
        }
    }

    private sealed class FakeGateway : IPersonalAnimeDataGateway
    {
        internal readonly List<PersonalAnimeChange> Applied = [];
        internal int CurrentEpisode = 4;
        internal AnimeTrackingStatus Status = AnimeTrackingStatus.Completed;
        internal bool PreviewChanged;
        internal int MaxApplied = int.MaxValue;
        internal IReadOnlyList<PersonalAnimeSelectionItem> Selection = [];
        internal PersonalAnimeSelectionQuery? LastQuery;
        public Task<IReadOnlyList<PersonalAnimeSelectionItem>> QuerySelectionAsync(
            PersonalAnimeSelectionQuery query, CancellationToken ct = default)
        {
            LastQuery = query;
            return Task.FromResult(Selection);
        }

        public Task<PersonalAnimeContextSnapshot> BuildContextAsync(
            PersonalAnimeContextRequest request, CancellationToken ct = default)
        {
            PersonalAnimeContextItem row = new(5, "work", null, null, null, [], [], [], Status, null,
                new(CurrentEpisode, 0, 0, DateTimeOffset.UnixEpoch), 8.5, null, [], [], null);
            return Task.FromResult(new PersonalAnimeContextSnapshot(
                "snapshot", request.Purpose, request.Categories, DateTimeOffset.UnixEpoch, [row], [], []));
        }

        public Task<PersonalAnimeChangeApplyResult> ApplyChangesAsync(
            PersonalAnimeChangeSet changes, CancellationToken ct = default)
        {
            if (PreviewChanged)
            {
                var conflict = new PersonalAnimeChangeResult(changes.Changes.Single().ChangeId, false, false, "conflict")
                {
                    PreviewChanged = true,
                };
                return Task.FromResult(new PersonalAnimeChangeApplyResult([conflict]));
            }
            var accepted = changes.Changes.Take(MaxApplied).ToArray();
            Applied.AddRange(accepted);
            return Task.FromResult(new PersonalAnimeChangeApplyResult(
                accepted.Select(c => new PersonalAnimeChangeResult(c.ChangeId, true, false, "ok")).ToArray()));
        }
    }
}
