using System.Net;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class FeedbackEndpointTests
{
    [Theory]
    [InlineData(true, "http://127.0.0.1:18764/")]
    [InlineData(false, "https://feedback.animeido.com/")]
    public void IsolatedDataNeverSubmitsToPublicInbox(bool isolated, string expected)
        => Assert.Equal(expected, FeedbackInbox.Endpoint(isolated).AbsoluteUri);

    [Fact]
    public void ReviewKeepsTheRequestIdOnlyWhileTheConfirmedContentIsUnchanged()
    {
        var image = new FeedbackAttachment("image.png", [1, 2]);
        var log = new FeedbackAttachment("trace.log", [3]);
        var draft = FeedbackSubmission.Review(null, "idea", "建议", image, log);
        var repeated = FeedbackSubmission.Review(draft, "idea", "建议", image, log);

        Assert.NotEqual(Guid.Empty, draft.RequestId);
        Assert.Equal(draft.RequestId, repeated.RequestId);
        Assert.Equal([image, log], repeated.Attachments);
        Assert.NotEqual(draft.RequestId, FeedbackSubmission.Review(draft, "problem", "建议", image, log).RequestId);
        Assert.NotEqual(draft.RequestId, FeedbackSubmission.Review(draft, "idea", "改过", image, log).RequestId);
        Assert.NotEqual(draft.RequestId, FeedbackSubmission.Review(draft, "idea", "建议", image, null).RequestId);
        var replaced = FeedbackSubmission.Review(draft, "idea", "建议", image, new("trace.log", [4]));
        Assert.NotEqual(draft.RequestId, replaced.RequestId);
    }

    [Fact]
    public async Task SuccessfulPostRequiresAReceiptFromTheFeedbackEndpoint()
    {
        const string receipt = "FB-0123456789abcdef0123456789abcdef";
        using var http = new HttpClient(new StubHttpHandler(request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/v1/feedback", request.RequestUri!.AbsolutePath);
            Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
            return new(HttpStatusCode.OK) { Content = new StringContent($$"""{"receipt":"{{receipt}}"}""") };
        })) { BaseAddress = new Uri("https://feedback.example.test") };

        Assert.Equal(receipt, await FeedbackInbox.SubmitAsync(http, Draft()));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"receipt":123}""")]
    [InlineData("""{"receipt":"FB-short"}""")]
    [InlineData("""{"receipt":"XX-0123456789abcdef0123456789abcdef"}""")]
    [InlineData("""{"receipt":"FB-0123456789abcdef0123456789abcdefg"}""")]
    [InlineData("""{"receipt":"FB-0123456789abcdef0123456789abcdeg"}""")]
    public async Task InvalidSuccessBodyDoesNotMasqueradeAsDelivery(string reply)
    {
        using var http = Reply(HttpStatusCode.OK, reply);
        await Assert.ThrowsAsync<InvalidDataException>(() => FeedbackInbox.SubmitAsync(http, Draft()));
    }

    [Fact]
    public async Task RateLimitOffersRetryAdviceWhileOtherFailuresKeepTheStatus()
    {
        using var busy = Reply(HttpStatusCode.TooManyRequests, "busy");
        var advice = await Assert.ThrowsAsync<InvalidDataException>(() => FeedbackInbox.SubmitAsync(busy, Draft()));
        Assert.Contains("一分钟后重试", advice.Message);

        using var unavailable = Reply(HttpStatusCode.ServiceUnavailable, "unavailable");
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => FeedbackInbox.SubmitAsync(unavailable, Draft()));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, error.StatusCode);
    }

    private static HttpClient Reply(HttpStatusCode status, string body)
        => new(new StubHttpHandler(_ => new(status) { Content = new StringContent(body) }))
        { BaseAddress = new Uri("https://feedback.example.test") };

    private static FeedbackSubmission Draft() => new(Guid.NewGuid(), "idea", "测试", []);
}
