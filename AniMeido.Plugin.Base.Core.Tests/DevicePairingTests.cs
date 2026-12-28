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
        using var http = Client(handler);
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

    [Fact]
    public async Task ManagingDevicesNeverReplacesTheConnectedIdentity()
    {
        using var paths = new MockAppDataPaths();
        var store = new SyncCredentialFile(Path.Combine(paths.RootDirectory, "key"), Mask, Mask);
        var handler = new PairingHandler();
        using var http = Client(handler);
        var pairing = new DevicePairing(http, store);
        await pairing.CreateAsync("测试电脑");

        await Assert.ThrowsAsync<InvalidOperationException>(() => pairing.JoinAsync("001234", "另一台"));
        Assert.Equal("001234", await pairing.InviteAsync());
        await pairing.RevokeAsync("other");

        Assert.True(pairing.Connected);
        Assert.Equal(["/spaces", "/invites", "/devices/revoke"], handler.Requests);
        Assert.True(new DevicePairing(http, store).Connected);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnwritableCredentialsRollBackTheNewConnectionAndKeepTheOriginalError(bool disconnected)
    {
        using var paths = new MockAppDataPaths();
        var file = Path.Combine(paths.RootDirectory, "key");
        var failure = new IOException("fixture cannot save credentials");
        var handler = new PairingHandler { OfflineOnDisconnect = disconnected };
        using var http = Client(handler);
        var pairing = new DevicePairing(http, new(file, _ => throw failure, Mask));

        var reported = await Assert.ThrowsAsync<IOException>(() => pairing.JoinAsync("001-234", "测试手机"));

        Assert.Same(failure, reported);
        Assert.False(pairing.Connected);
        Assert.False(File.Exists(file));
        Assert.Empty(Directory.EnumerateFiles(paths.RootDirectory, "key.*.tmp"));
        Assert.Equal(["/join", "/disconnect"], handler.Requests);
    }

    [Fact]
    public async Task RejectedOldSessionIsForgottenTogetherWithItsHistoryDirectory()
    {
        using var paths = new MockAppDataPaths();
        var store = new SyncCredentialFile(Path.Combine(paths.RootDirectory, "key"), Mask, Mask);
        var history = Guid.NewGuid().ToString("N");
        store.Save($"{PairingHandler.Token}:{history}");
        var handler = new PairingHandler { DisconnectStatus = HttpStatusCode.Unauthorized };
        using var http = Client(handler);
        var pairing = new DevicePairing(http, store);
        Assert.Equal(Path.Combine(paths.RootDirectory, history), pairing.HistoryDirectory(paths.RootDirectory));

        await pairing.DisconnectAsync();

        Assert.False(pairing.Connected);
        Assert.Equal(paths.RootDirectory, pairing.HistoryDirectory(paths.RootDirectory));
        Assert.False(new DevicePairing(http, store).Connected);
        Assert.Equal(["/disconnect"], handler.Requests);
    }

    [Fact]
    public async Task TemporaryDisconnectFailureKeepsTheSavedIdentityForRetry()
    {
        using var paths = new MockAppDataPaths();
        var store = new SyncCredentialFile(Path.Combine(paths.RootDirectory, "key"), Mask, Mask);
        var handler = new PairingHandler { DisconnectStatus = HttpStatusCode.ServiceUnavailable };
        using var http = Client(handler);
        var pairing = new DevicePairing(http, store);
        await pairing.CreateAsync("测试设备");

        await Assert.ThrowsAsync<HttpRequestException>(() => pairing.DisconnectAsync());

        Assert.True(pairing.Connected);
        Assert.True(new DevicePairing(http, store).Connected);
        Assert.Equal(["/spaces", "/disconnect"], handler.Requests);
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
        using var http = Client(handler);
        var pair = new DevicePairing(http, new(Path.Combine(paths.RootDirectory, "key"), Mask, Mask));
        await Assert.ThrowsAsync<ArgumentException>(() => pair.JoinAsync(code, "手机"));
        Assert.Empty(handler.Requests);
    }

    private static HttpClient Client(PairingHandler handler) => new(handler) { BaseAddress = new("https://fixture.invalid/") };

    private static byte[] Mask(byte[] data) => data.Select(b => (byte)(b ^ 71)).ToArray();
    private sealed class PairingHandler : HttpMessageHandler
    {
        public static readonly string Token = new('A', 64);
        public List<string> Requests { get; } = [];
        public bool OfflineOnDisconnect { get; init; }
        public HttpStatusCode DisconnectStatus { get; init; } = HttpStatusCode.OK;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add(path);
            if (path is "/join" or "/spaces")
            {
                Assert.Null(request.Headers.Authorization);
                if (path == "/join")
                    Assert.Equal("001234", (await request.Content!.ReadFromJsonAsync<Dictionary<string, string>>(ct))!["code"]);
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { token = Token }) };
            }

            Assert.Equal(Token, request.Headers.Authorization!.Parameter);
            switch (path)
            {
                case "/devices":
                    return new(HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(new[] { new { id = "1", name = "测试手机", current = true } }),
                    };
                case "/invites":
                    return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { code = "001234" }) };
                case "/devices/revoke":
                    Assert.Equal("other", (await request.Content!.ReadFromJsonAsync<Dictionary<string, string>>(ct))!["id"]);
                    return new(HttpStatusCode.OK);
                case "/disconnect":
                    if (OfflineOnDisconnect) throw new HttpRequestException("offline");
                    return new(DisconnectStatus);
                default:
                    throw new NotSupportedException(path);
            }
        }
    }
}
