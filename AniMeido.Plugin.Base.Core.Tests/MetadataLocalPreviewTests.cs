using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class MetadataLocalPreviewTests
{
    [Theory]
    [InlineData(true, "18765", "http://127.0.0.1:18765/")]
    [InlineData(false, "18765", "https://api.animeido.com:38443/")]
    [InlineData(true, null, "https://api.animeido.com:38443/")]
    public void LocalQueryServiceIsOnlyUsedForAnExplicitIsolatedPreview(bool isolated, string? port, string expected)
        => Assert.Equal(expected, MetadataServiceSettings.QueryEndpoint(isolated, port).AbsoluteUri);

    [Fact]
    public void InvalidPreviewPortDoesNotSilentlyUseTheOnlineService()
        => Assert.Throws<InvalidOperationException>(() => MetadataServiceSettings.QueryEndpoint(true, "0"));
}
