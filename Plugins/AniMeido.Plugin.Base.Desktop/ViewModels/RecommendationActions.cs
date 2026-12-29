using Microsoft.Extensions.Logging;

namespace AniMeido.Plugin.Base.ViewModels;

/// <summary>推荐页操作的准入与错误边界。离页取消确认和读取，不打断已经确认的个人写入。</summary>
internal sealed class RecommendationActions(ILogger logger, Action reportBusy, Action<string> reportError)
{
    // 关注可以与其他操作交错；失败只属于发起写入的那一次操作。
    private readonly AsyncLocal<Attempt?> _current = new();
    private bool _serialInProgress;

    internal async Task RunAsync(
        Func<CancellationToken, Task> action, CancellationToken visit, bool serialize = true)
    {
        if (visit.IsCancellationRequested) return;
        if (serialize && _serialInProgress)
        {
            reportBusy();
            return;
        }

        if (serialize) _serialInProgress = true;
        var previous = _current.Value;
        var attempt = new Attempt();
        _current.Value = attempt;
        try
        {
            await action(visit);
        }
        catch (OperationCanceledException) when (visit.IsCancellationRequested && !attempt.WriteFailed)
        {
        }
#pragma warning disable CA1031 // 页面操作的最终错误边界；显示提示，不让事件异常终止应用。
        catch (Exception error)
        {
            if (attempt.WriteFailed || !visit.IsCancellationRequested)
                logger.LogError(error, "Recommendation action failed.");
            if (!visit.IsCancellationRequested)
                reportError(error.Message);
        }
#pragma warning restore CA1031
        finally
        {
            _current.Value = previous;
            if (serialize) _serialInProgress = false;
        }
    }

    internal async Task<T> SaveAsync<T>(Func<CancellationToken, Task<T>> write, CancellationToken visit)
    {
        visit.ThrowIfCancellationRequested();
        try { return await write(CancellationToken.None); }
        catch
        {
            if (_current.Value is { } attempt) attempt.WriteFailed = true;
            throw;
        }
    }

    internal Task SaveAsync(Func<CancellationToken, Task> write, CancellationToken visit)
        => SaveAsync(async token => { await write(token); return true; }, visit);

    private sealed class Attempt
    {
        internal bool WriteFailed { get; set; }
    }
}
