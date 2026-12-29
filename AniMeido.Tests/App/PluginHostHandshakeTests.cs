using AniMeido.PluginProtocol;
using AniMeido.App.Services;
using System.Text.Json;

namespace AniMeido.Tests;

[Trait("Category", "Mechanism")]
public sealed class PluginHostHandshakeTests
{
    [Fact]
    public async Task MatchingProtocolAndCallbackReturnTheActualHostVersion()
    {
        await using var host = new InProcessPluginHost();
        var request = CreateHandshakeRequest(
            PluginHostProtocol.Version,
            InProcessPluginHost.Callback);

        var response = Assert.IsType<PluginHostHandshakeResponse>(
            await host.CallAsync(PluginHostRpcTargetNames.HandshakeAsync, request));

        Assert.Equal(PluginHostProtocol.Version, response.ProtocolVersion);
        var hostVersion = TestBuild.LoadAssembly("AniMeido.PluginHost").GetName().Version;
        Assert.NotNull(hostVersion);
        Assert.Equal(hostVersion.ToString(3), response.HostVersion);
    }

    [Theory]
    [InlineData(PluginHostProtocol.Version - 1)]
    [InlineData(PluginHostProtocol.Version + 1)]
    public async Task DifferentProtocolVersionIsRejected(int protocolVersion)
    {
        await using var host = new InProcessPluginHost();
        var request = CreateHandshakeRequest(protocolVersion, InProcessPluginHost.Callback);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.CallAsync(PluginHostRpcTargetNames.HandshakeAsync, request));

        Assert.Equal(
            $"IPC 协议版本不兼容：App={protocolVersion}, Host={PluginHostProtocol.Version}。",
            failure.Message);
    }

    [Theory]
    [InlineData("AniMeido.Handshake.Other")]
    [InlineData("animeido.handshake.callback")]
    public async Task CallbackPipeRequiresAnExactOrdinalMatch(string callbackPipeName)
    {
        await using var host = new InProcessPluginHost();
        var request = CreateHandshakeRequest(
            PluginHostProtocol.Version,
            callbackPipeName);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.CallAsync(PluginHostRpcTargetNames.HandshakeAsync, request));

        Assert.Equal("回调管道身份不匹配。", failure.Message);
    }

    private static JsonElement CreateHandshakeRequest(int protocolVersion, string callbackPipeName)
        => JsonSerializer.SerializeToElement(new PluginHostHandshakeRequest(
            protocolVersion, "1.0.0", "fixture-instance", callbackPipeName));
}
