using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class FeedbackEndpointTests
{
    [Theory]
    [InlineData(true, "http://127.0.0.1:18764/")]
    [InlineData(false, "https://feedback.animeido.com/")]
    public void IsolatedDataNeverSubmitsToPublicInbox(bool isolated, string expected)
        => Assert.Equal(expected, FeedbackSubmission.Endpoint(isolated).AbsoluteUri);
}
