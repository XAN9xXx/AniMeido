using AniMeido.Contracts.Models;
using System.Text.Json;
using Xunit;

namespace AniMeido.Plugin.Bangumi;
public class TransferTests
{
    [Theory]
    [InlineData(AnimeTrackingStatus.Watching,1,1)]
    [InlineData(AnimeTrackingStatus.Watching,-1,3)]
    [InlineData(AnimeTrackingStatus.PlanToWatch,1,3)]
    [InlineData(AnimeTrackingStatus.Following,1,1)]
    [InlineData(AnimeTrackingStatus.Completed,1,2)]
    [InlineData(AnimeTrackingStatus.Dropped,1,5)]
    [InlineData(AnimeTrackingStatus.Blocked,1,null)]
    [InlineData(AnimeTrackingStatus.NotInterested,1,null)]
    public void MapsOnlyApprovedStatuses(AnimeTrackingStatus status,int days,int? expected)
    {
        var today=new DateOnly(2026,11,26);
        Assert.Equal(expected,TransferRules.RemoteType(status,today.AddDays(days),today));
    }

    [Fact]
    public void WatchingWithNoAirDateCannotBeProjectedAutomatically()
        => Assert.Null(TransferRules.RemoteType(AnimeTrackingStatus.Watching, null, new DateOnly(2026, 11, 26)));

    [Theory]
    [InlineData(null, 0)]
    [InlineData(0.5, 1)]
    [InlineData(8.5, 9)]
    [InlineData(10.0, 10)]
    public void OnlyMissingScoresClearTheRemoteRating(double? score, int expected)
    {
        Assert.Equal(expected, TransferRules.Score(score));
    }
    [Theory]
    [InlineData(1, null)]
    [InlineData(2, AnimeTrackingStatus.Completed)]
    [InlineData(3, null)]
    [InlineData(4, null)]
    [InlineData(5, AnimeTrackingStatus.Dropped)]
    [InlineData(99, null)]
    public void ImportSuggestsOnlyUnambiguousMarksAndNeverChecksAnOverwrite(int type, AnimeTrackingStatus? suggested)
    {
        var mark = new RemoteMark(type, 8, "", [], true);
        var empty = new ImportPlan(new(null, null), mark);
        var existing = new ImportPlan(new(AnimeTrackingStatus.Following, 9), mark);

        Assert.Equal(suggested, empty.SuggestedStatus);
        Assert.Equal(suggested.HasValue, empty.SelectStatus);
        Assert.Equal(suggested, existing.SuggestedStatus);
        Assert.False(existing.SelectStatus);
        Assert.True(empty.SelectScore);
        Assert.True(existing.CanSetScore);
        Assert.False(existing.SelectScore);
    }

    [Theory]
    [InlineData(null, 0, false, false)]
    [InlineData(8.0, 0, true, false)]
    [InlineData(null, 8, true, true)]
    [InlineData(8.0, 8, false, false)]
    public void ImportOnlyChecksNewScoresAndOffersClearingAsAnExplicitChoice(
        double? local, int remote, bool available, bool selected)
    {
        var plan = new ImportPlan(new(null, local), new(3, remote, "", [], true));

        Assert.Equal(available, plan.CanSetScore);
        Assert.Equal(selected, plan.SelectScore);
    }

    [Fact]
    public void ImportRequiresAnAllowedMappingOnlyWhenChangingStatus()
    {
        Assert.Equal(
            [AnimeTrackingStatus.Following, AnimeTrackingStatus.Watching, AnimeTrackingStatus.PlanToWatch,
                AnimeTrackingStatus.Completed, AnimeTrackingStatus.Dropped],
            TransferRules.LocalStates.ToArray());
        Assert.False(ImportPlan.CanConfirm(false, false, null));
        Assert.True(ImportPlan.CanConfirm(false, true, null));
        Assert.False(ImportPlan.CanConfirm(true, true, null));
        Assert.False(ImportPlan.CanConfirm(true, false, AnimeTrackingStatus.Blocked));
        Assert.All(TransferRules.LocalStates, state => Assert.True(ImportPlan.CanConfirm(true, false, state)));
    }

    [Fact]
    public void BaselineIsPerAccountAndImportedDifferencesDoNotEcho()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var l=new LocalMark(AnimeTrackingStatus.Watching,8.5);
            var stamp=new SyncStamp(21,l,3,8);
            var store=new SyncBook(dir.FullName,100);
            store.Put(17,stamp);
            Assert.Equal(stamp,new SyncBook(dir.FullName,100).Find(17,21));
            Assert.Null(store.Find(17,22));
            Assert.Null(new SyncBook(dir.FullName,101).Find(17,21));
            var same=TransferRules.Push(l,3,stamp,3,8);
            Assert.False(same.Status||same.Score);
            var conflict=TransferRules.Push(l with{Rating=9.5},3,stamp,3,7);
            Assert.True(conflict.Score && conflict.Conflict);
            Assert.False(conflict.Status);
        }finally{dir.Delete(true);}
    }
    [Fact]
    public void ReverseMappingIgnoresAmbiguousMergedAndMissingEntries()
    {
        using var doc=JsonDocument.Parse("""{"items":[{"publicId":2,"status":"active","sourceIds":["14"]},{"publicId":3,"status":"active","sourceIds":["2","4"]},{"publicId":4,"status":"merged","sourceIds":["7"]}]}""");
        var only=Assert.Single(MappingClient.Reverse(doc.RootElement));
        Assert.Equal(2,only.Key); Assert.Equal(14,only.Value);
    }
}
