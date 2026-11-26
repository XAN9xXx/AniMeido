using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace AniMeido.Plugin.Bangumi;

public class CollectionTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task RequestsOnlyOwnAnimeAndReadsThePage(int filter)
    {
        using var http = new HttpClient(new Handler(req =>
        {
            Assert.Equal(HttpMethod.Get,req.Method);
            Assert.Equal("api.bgm.tv",req.RequestUri!.Host);
            Assert.Equal("/v0/users/hello%20world/collections",req.RequestUri.AbsolutePath);
            var query=System.Web.HttpUtility.ParseQueryString(req.RequestUri.Query);
            Assert.Equal("2",query["subject_type"]);
            Assert.Equal(filter==0?null:"3",query["type"]);
            Assert.Equal("12",query["limit"]); Assert.Equal("12",query["offset"]);
            Assert.Equal("Bearer",req.Headers.Authorization?.Scheme);
            Assert.Equal("fake",req.Headers.Authorization?.Parameter);
            return new(HttpStatusCode.OK){ Content=JsonContent.Create(new {total=14,data=new object[]{
              new {subject_id=8,type=3,rate=8,subject=new {name="Original",name_cn="",images=new {medium="https://lain.bgm.tv/pic/cover/m/example.jpg"}}},
              new {subject_id=42,type=1,rate=0}
            }})};
        }));
        var page=await new AccountClient(http).CollectionsAsync(new("fake","unused",DateTimeOffset.MaxValue),"hello world",filter,12,default);
        Assert.Collection(page.Items, a=>{Assert.Equal("Original",a.Title);Assert.NotNull(a.Cover);Assert.Equal("在看",a.Status);},
            b=>{Assert.Contains("42",b.Title);Assert.Null(b.Cover);Assert.Equal("",b.Rating);});
        Assert.False(page.HasNext);
        Assert.Equal(14,page.Total);
    }

    [Fact]
    public async Task EmptyPageCannotAdvanceAndUnauthorizedIsNotEmpty()
    {
        using var http=new HttpClient(new Handler(r=>new(HttpStatusCode.OK){Content=JsonContent.Create(new {total=12,data=Array.Empty<object>()})}));
        var page=await new AccountClient(http).CollectionsAsync(new("fake","unused",DateTimeOffset.MaxValue),"me",1,0,default);
        Assert.Empty(page.Items); Assert.False(page.HasNext);
        using var refused=new HttpClient(new Handler(r=>new(HttpStatusCode.Unauthorized)));
        var e=await Assert.ThrowsAsync<HttpRequestException>(()=>new AccountClient(refused).CollectionsAsync(new("fake","unused",DateTimeOffset.MaxValue),"me",1,0,default));
        Assert.Equal(HttpStatusCode.Unauthorized,e.StatusCode);
    }
    [Fact]
    public async Task LargeCollectionPageKeepsChineseTitleAndDoesNotLoadUntrustedCover()
    {
        var row=new {subject_id=2,type=2,rate=10,subject=new {name="Original",name_cn="中文名",
            short_summary=new string('x',4000),images=new {medium="https://example.invalid/pic.jpg"}}};
        using var http=new HttpClient(new Handler(_=>new(HttpStatusCode.OK) {Content=JsonContent.Create(
            new {total=13,data=Enumerable.Repeat(row,12)})})){MaxResponseContentBufferSize=32768};
        var page=await new AccountClient(http).CollectionsAsync(new("fake","unused",DateTimeOffset.MaxValue),"me",2,0,default);
        Assert.True(page.HasNext);
        Assert.Equal(12,page.Items.Length);
        Assert.All(page.Items,item=>{ Assert.Equal("中文名",item.Title); Assert.Null(item.Cover); Assert.Equal("我的评分 10",item.Rating); });
    }

    private sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)=>Task.FromResult(handle(req));
    }
}
