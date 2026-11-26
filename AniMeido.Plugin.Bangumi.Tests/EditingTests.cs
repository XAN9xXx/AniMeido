using System.Net;
using System.Text.Json;
using Xunit;

namespace AniMeido.Plugin.Bangumi;
public class EditingTests
{
    private static readonly Tokens Cred=new("fake","unused",DateTimeOffset.MaxValue);
    [Fact]
    public async Task EditingOnlyChangesSelectedFieldsAndCanExplicitlyClear()
    {
        var before=new RemoteMark(3,8,"keep",["tag"],true);
        var requests=0;
        using var http=new HttpClient(new Handler(async req=>{
            ++requests;
            Assert.Equal(HttpMethod.Patch,req.Method);
            Assert.Equal("https://api.bgm.tv/v0/users/-/collections/17",req.RequestUri!.AbsoluteUri);
            Assert.Equal("fake",req.Headers.Authorization!.Parameter);
            using var doc=JsonDocument.Parse(await req.Content!.ReadAsStringAsync());
            var obj=doc.RootElement;
            Assert.Equal(2,obj.EnumerateObject().Count());
            Assert.Equal(0,obj.GetProperty("rate").GetInt32());
            Assert.Empty(obj.GetProperty("tags").EnumerateArray());
            return new(HttpStatusCode.NoContent);
        }));
        var client=new AccountClient(http);
        await client.EditAsync(Cred,17,before,before with {Tags=["tag"]},default);
        await client.EditAsync(Cred,17,before,before with {Rate=0,Tags=[]},default);
        Assert.Equal(1,requests);
    }

    [Fact]
    public async Task EpisodeListAndUpdateUseEpisodeIdNotDisplayNumber()
    {
        using var http=new HttpClient(new Handler(async req=>{
            if(req.Method==HttpMethod.Get)
            {
                Assert.Equal("/v0/users/-/collections/17/episodes",req.RequestUri!.AbsolutePath);
                Assert.Contains("offset=24",req.RequestUri.Query);
                return new(HttpStatusCode.OK){Content=new StringContent("""{"total":25,"data":[{"episode":{"id":345,"sort":2.5,"name":"special","name_cn":""},"type":1}]}""")};
            }
            Assert.Equal(HttpMethod.Put,req.Method);
            Assert.Equal("/v0/users/-/collections/-/episodes/345",req.RequestUri!.AbsolutePath);
            using var doc=JsonDocument.Parse(await req.Content!.ReadAsStringAsync());
            Assert.Equal(2,doc.RootElement.GetProperty("type").GetInt32());
            return new(HttpStatusCode.NoContent);
        }));
        var client=new AccountClient(http);
        var page=await client.EpisodesAsync(Cred,17,24,default);
        var ep=Assert.Single(page.Items);
        Assert.Contains("2.5",ep.Label);
        Assert.False(page.HasNext);
        await client.SetEpisodeAsync(Cred,ep.Id,2,default);
    }
    [Fact]
    public async Task ProgressPreviewUsesOnlyNumberedMainEpisodesUpToLocalPosition()
    {
        using var http=new HttpClient(new Handler(async req=>{
            if(req.Method==HttpMethod.Get)
            {
                Assert.Contains("episode_type=0",req.RequestUri!.Query);
                return new(HttpStatusCode.OK){Content=new StringContent("""{"total":6,"data":[{"episode":{"id":41,"sort":1,"type":0},"type":0},{"episode":{"id":42,"sort":2,"type":0},"type":2},{"episode":{"id":43,"sort":3,"type":0},"type":3},{"episode":{"id":44,"sort":1.5,"type":0},"type":0},{"episode":{"id":45,"sort":2,"type":1},"type":0},{"episode":{"id":46,"sort":4,"type":0},"type":0}]}""")};
            }
            Assert.Equal(HttpMethod.Patch,req.Method);
            Assert.Equal("/v0/users/-/collections/17/episodes",req.RequestUri!.AbsolutePath);
            using var doc=JsonDocument.Parse(await req.Content!.ReadAsStringAsync());
            Assert.Equal(41,Assert.Single(doc.RootElement.GetProperty("episode_id").EnumerateArray()).GetInt32());
            Assert.Equal(2,doc.RootElement.GetProperty("type").GetInt32());
            return new(HttpStatusCode.NoContent);
        }));
        var client=new AccountClient(http);
        var page=await client.EpisodesAsync(Cred,17,0,default,true);
        var ep=Assert.Single(page.Items,e=>e.CanMarkWatched(3));
        await client.MarkWatchedAsync(Cred,17,[ep.Id],default);
    }

    [Fact]
    public async Task DifferentAccountCannotUseAPreviousAccountsPreview()
    {
        using var http=new HttpClient(new Handler(_=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {Content=new StringContent("""{"username":"new","id":456}""")})));
        var client=new AccountClient(http);
        await Assert.ThrowsAsync<InvalidDataException>(()=>client.VerifyOwnerAsync(Cred,123,default));
        await client.VerifyOwnerAsync(Cred,456,default);
    }
    [Fact]
    public void UnchangedEditorDraftDoesNotEnableSaveOrDiscardConfirmation()
    {
        var mark=new RemoteMark(3,8,"原评语",["旧标签"],true);
        Assert.False(mark.HasEdits(mark with{Tags=["旧标签"]}));
        Assert.True(mark.HasEdits(mark with{Comment=""}));
        Assert.True(mark.HasEdits(mark with{Private=false}));
    }
    private sealed class Handler(Func<HttpRequestMessage,Task<HttpResponseMessage>> handle):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct)=>handle(r);
    }
}
