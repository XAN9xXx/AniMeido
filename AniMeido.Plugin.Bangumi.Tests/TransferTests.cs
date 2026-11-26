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
        Assert.Null(TransferRules.RemoteType(AnimeTrackingStatus.Watching,null,today));
        Assert.Equal(9,TransferRules.Score(8.5));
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
