using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace AniMeido.Plugin.Bangumi;

public class AccountTests
{
    [Fact]
    public async Task BrowserReturnsToInitiatingDeviceBeforeTokensAreRedeemed()
    {
        var server = new FakeRelay();
        using var http = new HttpClient(server);
        var client = new AccountClient(http);
        var tokens = await client.ConnectAsync(url =>
        {
            Assert.Equal("bgm.tv", url.Host);
            _ = Task.Run(async () =>
            {
                using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
                await browser.GetAsync($"http://127.0.0.1:{server.Port}/bangumi?state=teststate&ticket=testticket");
            });
        }, new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
        Assert.Equal("fake-access", tokens.Access);
        Assert.Equal("fake-refresh", tokens.Refresh);
        Assert.True(server.ProofMatches);
        var profile = await client.IdentityAsync(tokens, default);
        Assert.Equal("花", profile.Name);
        Assert.Equal("fake-access",server.ProfileToken);
    }

    [Fact]
    public void WindowsStoreKeepsOnlyEncryptedTokensAndDisconnectRemovesThem()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("AniMeido-test-account-");
        try
        {
            var path = Path.Combine(dir.FullName,"account.bin");
            var store = new TokenStore(path);
            var token = new Tokens("plaintext-access-sentinel", "plaintext-refresh-sentinel", DateTimeOffset.UtcNow.AddHours(2));
            store.Save(token);
            Assert.DoesNotContain(token.Access, System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(path)));
            Assert.Equal(token, new TokenStore(path).Load());
            store.Clear();
            Assert.Null(store.Load());
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("invalid_client","应用凭据")]
    [InlineData("invalid_grant","重新连接")]
    [InlineData("anything-secret","刷新")]
    public async Task RejectionKeepsSafeActionableContext(string error,string expected)
    {
        using var http=new HttpClient(new RejectRelay(error));
        var client = new AccountClient(http);
        var ex=await Assert.ThrowsAsync<RelayAuthorizationException>(() => client.RefreshAsync(
            new Tokens("fake","fake-refresh",DateTimeOffset.UtcNow),default));
        Assert.Contains(expected,ex.Message);
        Assert.DoesNotContain("anything-secret",ex.Message);
        Assert.DoesNotContain("do-not-echo",ex.Message);
    }

    private sealed class RejectRelay(string error) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
                { Content = JsonContent.Create(new { error, error_description="do-not-echo" }) });
    }

    private sealed class FakeRelay : HttpMessageHandler
    {
        public int Port;
        public bool ProofMatches;
        public string? ProfileToken;
        private string? _challenge;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
        {
            object response;
            if(req.RequestUri!.AbsolutePath == "/v0/me")
            {
                ProfileToken=req.Headers.Authorization?.Parameter;
                response=new { nickname="花", username="hana", avatar=new { medium="https://lain.bgm.tv/avatar.jpg" } };
            }
            else
            {
                Assert.Equal("https", req.RequestUri.Scheme);
                Assert.Equal("auth.animeido.com", req.RequestUri.Host);
                Assert.True(req.Content!.Headers.ContentLength is > 0 and <= 8192);
                using var data=JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));
                var d=data.RootElement;
                if(req.RequestUri.AbsolutePath == "/bangumi/start")
                {
                    Port=d.GetProperty("port").GetInt32();
                    _challenge=d.GetProperty("challenge").GetString();
                    response=new { state="teststate", authorize="https://bgm.tv/oauth/authorize?state=teststate" };
                }
                else
                {
                    Assert.Equal("/bangumi/redeem", req.RequestUri.AbsolutePath);
                    Assert.Equal("testticket", d.GetProperty("ticket").GetString());
                    ProofMatches=AccountClient.Challenge(d.GetProperty("proof").GetString()!)==_challenge;
                    response=new { access_token="fake-access", refresh_token="fake-refresh", expires_in=604800 };
                }
            }
            return new HttpResponseMessage(HttpStatusCode.OK){Content=JsonContent.Create(response)};
        }
    }
}
