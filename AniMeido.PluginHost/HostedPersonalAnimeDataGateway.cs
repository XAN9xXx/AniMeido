using AniMeido.Contracts.PersonalAnime;
using AniMeido.PluginProtocol;

namespace AniMeido.PluginHost;

internal sealed class HostedPersonalAnimeDataGateway : IPersonalAnimeDataGateway
{
    private readonly JsonPipeRpcClient _client;
    // 管道客户端只接收一个取消令牌。排队仍用调用方令牌，已发出的读请求则必须留在本轮读完。
    private readonly SemaphoreSlim _calls = new(1, 1);

    public HostedPersonalAnimeDataGateway(JsonPipeRpcClient client)
        => _client = client;

    public async Task<IReadOnlyList<PersonalAnimeSelectionItem>>
        QuerySelectionAsync(
            PersonalAnimeSelectionQuery query,
            CancellationToken cancellationToken = default)
        => await ReadAsync<PersonalAnimeSelectionItem[]>(nameof(QuerySelectionAsync), query, cancellationToken);

    public Task<PersonalAnimeContextSnapshot> BuildContextAsync(
        PersonalAnimeContextRequest request,
        CancellationToken cancellationToken = default)
        => ReadAsync<PersonalAnimeContextSnapshot>(nameof(BuildContextAsync), request, cancellationToken);

    private async Task<T> ReadAsync<T>(string method, object argument, CancellationToken cancellationToken)
    {
        await _calls.WaitAsync(cancellationToken).ConfigureAwait(false);
        var transport = new CancellationTokenSource();
        var reply = _client.InvokeAsync<T>(method, [argument], transport.Token);
        try
        {
            return await reply.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // 取消窗口等待不应中断共享管道的半帧。仅在调用方放弃等待后限制收尾时间。
            if (!reply.IsCompleted) transport.CancelAfter(TimeSpan.FromSeconds(30));
            _ = FinishReadAsync(reply, transport);
        }
    }

    private async Task FinishReadAsync(Task reply, CancellationTokenSource transport)
    {
        // 调用方已取得结果或取消；仍需观察迟到的业务错误和超时。
        await reply.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        transport.Dispose();
        _calls.Release();
    }

    public async Task<PersonalAnimeChangeApplyResult> ApplyChangesAsync(
        PersonalAnimeChangeSet changeSet,
        CancellationToken cancellationToken = default)
    {
        await _calls.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // 写入不能像查询一样放弃结果后继续复用连接，更不能自动重试。
            return await _client.InvokeAsync<PersonalAnimeChangeApplyResult>(
                nameof(ApplyChangesAsync), [changeSet], cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _calls.Release();
        }
    }
}
