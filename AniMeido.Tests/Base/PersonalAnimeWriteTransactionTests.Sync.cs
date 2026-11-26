using AniMeido.Contracts.Models;
using AniMeido.Contracts.PersonalAnime;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;
public sealed partial class PersonalAnimeWriteTransactionTests
{
    [Fact]
    public async Task SyncGateway_PagesPositiveTrackedIdsAndPreservesNotesWhenRatingIsImported()
    {
        await RunProductionMigrationAsync();
        var gateway=new PersonalAnimeDataGateway(DbFactory,null!,null!,null!,null!,null!,null!,null!,null!,new NoOpNotificationService());
        var tracking=new TrackingService(DbFactory);
        foreach(var id in new[]{5,3,12}) await tracking.SetStatusAsync(id,AnimeTrackingStatus.Watching);
        var first=await gateway.QuerySelectionAsync(new(Limit:2){AfterTrackingId=0});
        Assert.Equal(new[]{3,5},first.Select(x=>x.AnimeId));
        var second=await gateway.QuerySelectionAsync(new(Limit:2){AfterTrackingId=5});
        Assert.Equal(12,Assert.Single(second).AnimeId);
        var note=new PersonalAnimeChange("note",PersonalAnimeChangeKind.ReplaceArchiveSummary,5,"test","test",Text:"keep");
        var rate=new PersonalAnimeChange("rate",PersonalAnimeChangeKind.SetPersonalRating,5,"test","test"){Rating=7.5};
        var result=await gateway.ApplyChangesAsync(new("test",[note,rate]));
        Assert.All(result.Results,r=>Assert.True(r.Applied,r.Message));
        Assert.Equal("keep",await ScalarAsync("SELECT SummaryNote FROM anime_archives WHERE AnimeId=5"));
        Assert.Equal(7.5,(await gateway.QuerySelectionAsync(new(){AfterTrackingId=3})).First().PersonalRating);
        Assert.True((await gateway.ApplyChangesAsync(new("test",[rate]))).Results.Single().WasAlreadyApplied);
        Assert.False((await gateway.ApplyChangesAsync(new("test",[rate with{ChangeId="bad",Rating=7.2}]))).Results.Single().Applied);
    }
}
