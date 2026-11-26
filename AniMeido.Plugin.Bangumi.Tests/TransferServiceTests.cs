using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AniMeido.Contracts.Models;
using AniMeido.Contracts.PersonalAnime;
using Xunit;

namespace AniMeido.Plugin.Bangumi;
public class TransferServiceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreviewIsReadOnlyAndChangedRemoteCannotBeOverwritten(bool drift)
    {
        using var f=new Fixture();
        var preview=await f.Service.PreviewAsync(f.Tokens,"me",f.Row,default);
        Assert.Empty(f.WriteMethods);
        if(drift)f.Rate=7;
        if(drift)
        {
            await Assert.ThrowsAsync<PreviewChangedException>(()=>f.Service.ApplyAsync(false,f.Tokens,"me",preview,new(true,true,null,2),default));
            Assert.Empty(f.WriteMethods);
        }
        else
        {
            await f.Service.ApplyAsync(false,f.Tokens,"me",preview,new(true,true,null,2),default);
            Assert.Equal(new[]{"PATCH"},f.WriteMethods);
            Assert.Equal(9,f.WrittenRate);
            Assert.NotNull(f.Book.Find(5,17));
        }
    }
    [Fact]
    public async Task ImportOnlyApprovedScoreLeavesExistingTrackingAndDoesNotWriteRemote()
    {
        using var f=new Fixture();
        var p=await f.Service.PreviewAsync(f.Tokens,"me",f.Row,default);
        await f.Service.ApplyAsync(true,f.Tokens,"me",p,new(false,true,null,null),default);
        var c=Assert.Single(f.Gateway.Applied);
        Assert.Equal(PersonalAnimeChangeKind.SetPersonalRating,c.Kind);Assert.Equal((double?)8,c.Rating);
        Assert.Empty(f.WriteMethods);
        Assert.Equal(new LocalMark(AnimeTrackingStatus.Completed,8),f.Book.Find(5,17)!.Local);
    }
    [Fact]
    public async Task UnknownWriteOutcomeIsRecordedBeforeSendAndNeverAutomaticallyReplayed()
    {
        using var f=new Fixture();
        var p=await f.Service.PreviewAsync(f.Tokens,"me",f.Row,default);
        f.DropReply=true;
        await Assert.ThrowsAsync<HttpRequestException>(()=>f.Service.ApplyAsync(false,f.Tokens,"me",p,new(true,true,null,2),default));
        var entry=Assert.Single(new SyncBook(f.Dir,123).Pending);
        Assert.Equal(17,entry.Subject);
        Assert.Empty(new SyncBook(f.Dir,987).Pending);
        await f.Service.PreviewAsync(f.Tokens,"me",f.Row,default);
        Assert.Single(f.WriteMethods);
    }

    [Fact]
    public async Task ExplicitRefusalStopsWithoutPendingOrAutomaticRetry()
    {
        using var f=new Fixture{Refused=true};
        var p=await f.Service.PreviewAsync(f.Tokens,"me",f.Row,default);
        var ex=await Assert.ThrowsAsync<HttpRequestException>(()=>f.Service.ApplyAsync(false,f.Tokens,"me",p,new(true,true,null,2),default));
        Assert.Equal(HttpStatusCode.Forbidden,ex.StatusCode);
        Assert.Empty(f.Book.Pending);
        Assert.Null(f.Book.Find(5,17));
        Assert.Single(f.WriteMethods);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EpisodeProgressIsRecheckedBeforeSaving(bool newer)
    {
        using var f=new Fixture();
        var p=await f.Service.PreviewAsync(f.Tokens,"me",f.Row,default);
        var count=await f.Service.ProgressAsync(f.Row,default);
        EpisodeMark[] choice=[new(411,"2",0,2,0)];
        if(newer)f.Gateway.CurrentEpisode++;
        if(newer)
        {
            await Assert.ThrowsAsync<PreviewChangedException>(()=>f.Service.ApplyEpisodesAsync(f.Tokens,"me",p,count,0,choice,default));
            Assert.Empty(f.WriteMethods);
        }
        else
        {
            await f.Service.ApplyEpisodesAsync(f.Tokens,"me",p,count,0,choice,default);
            Assert.Equal(new[]{"PATCH"},f.WriteMethods);
        }
        Assert.Empty(f.Book.Pending);
    }

    private sealed class Fixture:HttpMessageHandler
    {
        internal readonly Tokens Tokens=new("fake","unused",DateTimeOffset.MaxValue);
        internal readonly TransferRow Row=new(5,17,"work",new DateOnly(2020,1,1));
        internal readonly FakeGateway Gateway=new();
        internal readonly SyncBook Book;
        internal readonly TransferService Service;
        internal readonly List<string> WriteMethods=[];
        internal int Rate=8,WrittenRate;
        internal bool DropReply,Refused;
        internal string Dir=>_dir.FullName;
        private readonly DirectoryInfo _dir=Directory.CreateTempSubdirectory();
        private readonly HttpClient _http;
        public Fixture(){_http=new(this,false);Book=new(_dir.FullName,123);Service=new(Gateway,new AccountClient(_http),new MappingClient(_http),Book);}
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
        {
            if(req.RequestUri!.Host=="api.animeido.com")
            {
                Assert.Null(req.Headers.Authorization);
                return new(HttpStatusCode.OK){Content=JsonContent.Create(new{items=new[]{new{publicId=5,status="active",sourceIds=new[]{"17"}}}})};
            }
            Assert.Equal("api.bgm.tv",req.RequestUri.Host);
            if(req.RequestUri.AbsolutePath.EndsWith("/episodes"))
            {
                if(req.Method==HttpMethod.Get)return new(HttpStatusCode.OK){Content=new StringContent("""{"total":1,"data":[{"type":0,"episode":{"id":411,"type":0,"sort":2}}]}""")};
                WriteMethods.Add(req.Method.Method);
                return new(HttpStatusCode.NoContent);
            }
            if(req.Method==HttpMethod.Get)return new(HttpStatusCode.OK){Content=JsonContent.Create(new{type=3,rate=Rate,subject_id=17,subject_type=2,@private=true})};
            WriteMethods.Add(req.Method.Method);
            if(Refused)return new(HttpStatusCode.Forbidden);
            if(DropReply)throw new HttpRequestException("reply lost");
            using var doc=JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));
            WrittenRate=doc.RootElement.GetProperty("rate").GetInt32();
            Assert.False(doc.RootElement.TryGetProperty("private",out _));
            return new(HttpStatusCode.NoContent);
        }
        protected override void Dispose(bool disposing){if(disposing){_http.Dispose();_dir.Delete(true);}base.Dispose(disposing);}
    }
    private sealed class FakeGateway:IPersonalAnimeDataGateway
    {
        internal List<PersonalAnimeChange> Applied=[];
        internal int CurrentEpisode=4;
        public Task<IReadOnlyList<PersonalAnimeSelectionItem>> QuerySelectionAsync(PersonalAnimeSelectionQuery q,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<PersonalAnimeContextSnapshot> BuildContextAsync(PersonalAnimeContextRequest r,CancellationToken ct=default)
        {
            PersonalAnimeContextItem row=new(5,"work",null,null,null,[],[],[],AnimeTrackingStatus.Completed,null,new(CurrentEpisode,0,0,DateTimeOffset.UnixEpoch),8.5,null,[],[],null);
            return Task.FromResult(new PersonalAnimeContextSnapshot("snapshot",r.Purpose,r.Categories,DateTimeOffset.UtcNow,[row],[],[]));
        }
        public Task<PersonalAnimeChangeApplyResult> ApplyChangesAsync(PersonalAnimeChangeSet changes,CancellationToken ct=default)
        {Applied.AddRange(changes.Changes);return Task.FromResult(new PersonalAnimeChangeApplyResult(changes.Changes.Select(c=>new PersonalAnimeChangeResult(c.ChangeId,true,false,"ok")).ToArray()));}
    }
}
