using System.Text;
using System.Text.Json;
using Xunit;

namespace AniMeido.Updates.Tests;

public sealed class PluginCatalogTests
{
    [Theory]
    [InlineData("valid")]
    [InlineData("bad-signature")]
    [InlineData("wrong-channel")]
    [InlineData("http")]
    [InlineData("duplicate")]
    [InlineData("range")]
    public async Task CatalogRequiresSignedCompatibleMetadata(string scenario)
    {
        using var key = TestData.Key();
        var entry = new { id = "AniMeido.Plugin.Test", name = "示例", description = "说明", version = "1.2.0",
            minAppVersion = "3.0.0", maxAppVersion = scenario == "range" ? "2.0.0" : null,
            package = new { urls = new[] { scenario == "http" ? "http://example.invalid/p" : "https://example.invalid/p" },
                size = 1234L, sha256 = new string('a', 64) } };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, channel = "stable", plugins = scenario == "duplicate" ? new[] { entry, entry } : new[] { entry } });
        var signature = UpdateSignature.Sign(bytes, key);
        if (scenario == "bad-signature") bytes[^1] = (byte)' ';
        using var input = new MemoryStream(bytes);
        using var sig = new MemoryStream(signature);
        var read = PluginCatalogReader.ReadAsync(input, sig, [TestData.Public(key)], scenario == "wrong-channel" ? "preview" : "stable", default);
        if (scenario != "valid") { await Assert.ThrowsAsync<UpdateException>(() => read); return; }
        var plugin = Assert.Single(await read);
        Assert.Equal("示例", plugin.Name);
        Assert.True(plugin.Supports(new Version(3,0,0)));
        Assert.False(plugin.Supports(new Version(2,9,9)));
    }
}
