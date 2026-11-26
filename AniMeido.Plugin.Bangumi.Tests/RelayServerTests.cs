using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Web;
using AniMeido.BangumiRelay;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AniMeido.Plugin.Bangumi;

public class RelayServerTests
{
    [Fact]
    public async Task NativeClientFinishesBrowserHandoffAndRefreshThroughRealHttpRelay()
    {
        var provider = new Provider();
        using var upstream = new HttpClient(provider);
        await using var app = Relay.Build("test-client", "server-only", upstream, 0);
        await app.StartAsync();
        var origin = new Uri(Assert.Single(app.Services.GetRequiredService<IServer>().Features
            .Get<IServerAddressesFeature>()!.Addresses));
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var client = new AccountClient(http, origin);
        Task browser = Task.CompletedTask;
        var tokens = await client.ConnectAsync(login => browser = ReturnAsync(login), limit.Token);
        await browser;
        Assert.Equal("fake-access", tokens.Access);
        Assert.Equal("fake-refresh", (await client.RefreshAsync(tokens, limit.Token)).Refresh);
        Assert.Equal(new[] { "authorization_code", "refresh_token" }, provider.Grants);
        using var invalid = await http.PostAsJsonAsync(new Uri(origin, "/bangumi/refresh"), new { refresh_token = "invalid" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.DoesNotContain("private detail", await invalid.Content.ReadAsStringAsync());
        using var foreign = new HttpRequestMessage(HttpMethod.Post, new Uri(origin, "/bangumi/start"));
        foreign.Headers.Add("Origin", "https://example.invalid");
        foreign.Content = JsonContent.Create(new { port = 4000, challenge = new string('a',43) });
        using var refused = await http.SendAsync(foreign);
        Assert.False(refused.IsSuccessStatusCode);

        async Task ReturnAsync(Uri login)
        {
            var query = HttpUtility.ParseQueryString(login.Query);
            Assert.Equal("https://auth.animeido.com/bangumi/callback", query["redirect_uri"]);
            Assert.DoesNotContain("server-only", login.AbsoluteUri);
            var callback = new Uri(origin, "/bangumi/callback?state=" + query["state"] + "&code=upstream-code");
            using var reply = await http.GetAsync(callback);
            Assert.Equal(HttpStatusCode.SeeOther, reply.StatusCode);
            Assert.True(reply.Headers.CacheControl!.NoStore);
            var location = reply.Headers.Location!;
            Assert.True(location.IsLoopback);
            Assert.DoesNotContain("upstream-code", location.AbsoluteUri);
            using var repeat = await http.GetAsync(callback);
            Assert.Equal(HttpStatusCode.BadRequest, repeat.StatusCode);
            using var local = await http.GetAsync(location);
            local.EnsureSuccessStatusCode();
        }
    }

    [Fact]
    public void TicketRequiresDeviceProofIsSingleUseAndExpires()
    {
        var now = DateTimeOffset.UnixEpoch;
        var store = new Sessions(() => now);
        var proof = new string('a',43);
        string Begin() => store.Begin(51234,AccountClient.Challenge(proof));
        string Ticket(string s) => HttpUtility.ParseQueryString(new Uri(store.Callback(s,"code")).Query)["ticket"]!;
        var state = Begin();
        var ticket = Ticket(state);
        Assert.Throws<ArgumentException>(() => store.Take(state,ticket,new string('b',43)));
        Assert.Equal("code", store.Take(state,ticket,proof));
        Assert.Throws<ArgumentException>(() => store.Take(state,ticket,proof));
        state = Begin(); ticket = Ticket(state);
        now = now.AddMinutes(1);
        Assert.Throws<ArgumentException>(() => store.Take(state,ticket,proof));
        state = Begin();
        Assert.Contains("error=denied",store.Callback(state,null));
        Assert.Throws<ArgumentException>(() => store.Callback(state,"code"));
        state = Begin(); now = now.AddMinutes(6);
        Assert.Throws<ArgumentException>(() => store.Callback(state,"code"));
    }

    private sealed class Provider : HttpMessageHandler
    {
        internal readonly List<string> Grants = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("https://auth.animeido.com/_egress/bangumi/token", request.RequestUri!.AbsoluteUri);
            var fields = HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(ct));
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal("server-only", request.Headers.Authorization?.Parameter);
            Assert.Null(fields["client_secret"]);
            Assert.Null(fields["redirect_uri"]);
            Assert.Null(fields["client_id"]);
            if (fields["refresh_token"] == "invalid") return new(HttpStatusCode.BadRequest)
                { Content = JsonContent.Create(new { error="invalid_grant", error_description="private detail" }) };
            Grants.Add(fields["grant_type"]!);
            if (fields["grant_type"]=="authorization_code") Assert.Equal("upstream-code",fields["code"]);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { access_token="fake-access", refresh_token="fake-refresh", expires_in=3600 }) };
        }
    }
}
