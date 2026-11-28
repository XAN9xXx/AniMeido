using System.Net;
using System.Net.Http.Json;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public class DevicePairingTests
{
    [Fact]
    public async Task PairingDoesNotReadOrWriteWorks_AndReopeningRestoresIdentity()
    {
        using var path = new MockAppDataPaths();
        var file = Path.Combine(path.RootDirectory, "credential");
        var store = new SyncCredentialFile(file, Mask, Mask);
        var handler = new PairingHandler();
        using var http = new HttpClient(handler) { BaseAddress = new("http://127.0.0.1:18768/") };
        var pairing = new DevicePairing(http, store);
        await pairing.JoinAsync("0011 2233-4455 6677", "测试手机");
        Assert.DoesNotContain(PairingHandler.Token, File.ReadAllText(file));
        var reopened = new DevicePairing(http, store);
        Assert.True(reopened.Connected);
        Assert.Equal("测试手机", Assert.Single(await reopened.DevicesAsync()).Name);
        await reopened.DisconnectAsync();
        Assert.False(new DevicePairing(http, store).Connected);
        Assert.Equal(["/join", "/devices", "/disconnect"], handler.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Recovery_PersistsNewIdentityBeforeRequestAndStartsFreshHistory(bool loseReply)
    {
        using var paths = new MockAppDataPaths();
        string file = Path.Combine(paths.RootDirectory, "connection");
        var store = new SyncCredentialFile(file, Mask, Mask);
        var transport = new RecoveryHandler(store, loseReply);
        using var http = new HttpClient(transport) { BaseAddress = new("http://127.0.0.1/") };
        var pair = new DevicePairing(http, store);
        var code = DevicePairing.NewRecoveryCode();
        if (loseReply) await Assert.ThrowsAsync<InvalidOperationException>(() => pair.RecoverAsync(code, "新手机"));
        else await pair.RecoverAsync(code, "新手机");
        var reopened = new DevicePairing(http, store);
        Assert.True(reopened.Connected);
        Assert.NotEqual(paths.RootDirectory, reopened.HistoryDirectory(paths.RootDirectory));
        Assert.Equal(pair.HistoryDirectory(paths.RootDirectory), reopened.HistoryDirectory(paths.RootDirectory));
        var token = http.DefaultRequestHeaders.Authorization!.Parameter!;
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(token))), transport.Key);
        Assert.DoesNotContain(code, store.Load()!);
    }

    private sealed class RecoveryHandler(SyncCredentialFile store, bool loseReply) : HttpMessageHandler
    {
        public string? Key { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("/recover", request.RequestUri!.AbsolutePath);
            Assert.NotNull(store.Load());
            Assert.Null(request.Headers.Authorization);
            var data = await request.Content!.ReadFromJsonAsync<System.Text.Json.JsonElement>(ct);
            Key = data.GetProperty("deviceKey").GetString();
            if (loseReply) throw new HttpRequestException("模拟丢失回包");
            return new(HttpStatusCode.OK);
        }
    }
    private static byte[] Mask(byte[] data) => data.Select(b => (byte)(b ^ 71)).ToArray();
    private sealed class PairingHandler : HttpMessageHandler
    {
        public static readonly string Token = new('A', 64);
        public List<string> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add(path);
            if (path == "/join")
            {
                Assert.Null(request.Headers.Authorization);
                Assert.Contains("0011223344556677", await request.Content!.ReadAsStringAsync(ct));
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new {token=Token}) };
            }
            Assert.Equal(Token, request.Headers.Authorization!.Parameter);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new[] { new { id="1", name="测试手机", current=true } }) };
        }
    }
}
