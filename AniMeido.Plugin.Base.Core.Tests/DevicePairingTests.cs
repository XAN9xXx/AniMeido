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
        await pairing.JoinAsync("001 234", "测试手机");
        Assert.DoesNotContain(PairingHandler.Token, File.ReadAllText(file));
        var reopened = new DevicePairing(http, store);
        Assert.True(reopened.Connected);
        Assert.Equal("测试手机", Assert.Single(await reopened.DevicesAsync()).Name);
        await reopened.DisconnectAsync();
        Assert.False(new DevicePairing(http, store).Connected);
        Assert.Equal(["/join", "/devices", "/disconnect"], handler.Requests);
    }

    [Theory]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("abc123")]
    [InlineData("１２３４５６")]
    public async Task InvalidShortCodeNeverMakesARequest(string code)
    {
        using var paths = new MockAppDataPaths();
        var handler = new PairingHandler();
        using var http = new HttpClient(handler) { BaseAddress = new("http://127.0.0.1/") };
        var pair = new DevicePairing(http, new(Path.Combine(paths.RootDirectory, "key"), Mask, Mask));
        await Assert.ThrowsAsync<ArgumentException>(() => pair.JoinAsync(code, "手机"));
        Assert.Empty(handler.Requests);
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
                Assert.Contains("001234", await request.Content!.ReadAsStringAsync(ct));
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new {token=Token}) };
            }
            Assert.Equal(Token, request.Headers.Authorization!.Parameter);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new[] { new { id="1", name="测试手机", current=true } }) };
        }
    }
}
