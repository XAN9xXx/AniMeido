namespace AniMeido.Tests;

[Trait("Category", "Mechanism")]
public sealed class PluginHostStopFailureWiringTests
{
    [Fact]
    public void ShutdownPublishesItsResultBeforeTheExitObserverCanTakeTheGate()
    {
        var source = ReadSource("Services", "PluginHostSession.cs");
        var body = Between(source, "private async Task CleanupWithGateAsync(", "private TaskCompletionSource PublishDeferredCleanup(");
        var finish = body.IndexOf("CompleteStopLifecycle();", StringComparison.Ordinal);
        var release = body.IndexOf("_gate.Release();", StringComparison.Ordinal);
        var result = body.IndexOf("completion.TrySetResult();", StringComparison.Ordinal);
        var failure = body.IndexOf("completion.TrySetException(failure);", StringComparison.Ordinal);

        Assert.True(finish >= 0 && result >= 0 && failure >= 0);
        Assert.True(release > finish && release > result && release > failure);
    }

    private static string ReadSource(params string[] relative)
        => File.ReadAllText(Path.Combine(
            new[] { AppDataRootsTests.RepositoryRoot, "AniMeido.Desktop" }
                .Concat(relative).ToArray()));

    private static string Between(string source, string start, string end)
    {
        var first = source.IndexOf(start, StringComparison.Ordinal);
        var last = source.IndexOf(end, first + start.Length, StringComparison.Ordinal);
        Assert.True(first >= 0 && last > first);
        return source[first..last];
    }
}
