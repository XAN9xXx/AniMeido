using System.IO.Pipes;

namespace AniMeido.Tests;

internal sealed class PipePair : IAsyncDisposable
{
    internal NamedPipeServerStream Server { get; }
    internal NamedPipeClientStream Client { get; }

    private PipePair(string name)
    {
        Server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        Client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
    }

    internal static async Task<PipePair> OpenAsync(CancellationToken cancellationToken = default)
    {
        var pair = new PipePair($"AniMeido-Rpc-{Guid.NewGuid():N}");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await Task.WhenAll(pair.Server.WaitForConnectionAsync(timeout.Token), pair.Client.ConnectAsync(timeout.Token));
            return pair;
        }
        catch
        {
            await pair.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try { await Client.DisposeAsync(); }
        finally { await Server.DisposeAsync(); }
    }
}
