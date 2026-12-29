using Microsoft.Extensions.Logging;

namespace AniMeido.Plugin.Base.ViewModels;

/// <summary>标签页的收藏操作独立于作品查询。读取只认最新结果，已接纳的写入不随页面离开取消。</summary>
internal sealed class TagFavoriteState(
    Func<string, Task<bool>> read,
    Func<string, Task> save,
    Func<string, Task> remove,
    ILogger logger)
{
    private enum Operation { None, Read, Write }

    private string? _tag;
    private int _version;
    private Operation _active;
    private Operation _failed;
    private bool _saved;
    private Task _write = Task.CompletedTask;

    internal event Action? Changed;

    internal bool CanInvoke => _tag is not null && _active == Operation.None;
    internal string Caption => _failed == Operation.Read ? "重试" : _saved ? "已收藏" : "收藏标签";
    internal string Message => _failed switch
    {
        Operation.Read => "收藏状态读取失败",
        Operation.Write => "收藏未能更改，请重试。",
        _ => string.Empty,
    };

    internal Task RefreshAsync(string tag)
    {
        if (_tag != tag)
        {
            _tag = tag;
            _saved = false;
            _failed = Operation.None;
        }
        return ReadAsync(tag);
    }

    internal void Suspend()
    {
        _tag = null;
        ++_version;
    }

    internal Task InvokeAsync()
    {
        if (_active == Operation.Write) return _write;
        if (!CanInvoke || _tag is not { } tag) return Task.CompletedTask;
        if (_failed == Operation.Read) return ReadAsync(tag);
        return _write = WriteAsync(tag, !_saved);
    }

    private async Task ReadAsync(string tag)
    {
        var version = ++_version;
        _active = Operation.Read;
        Changed?.Invoke();
        try
        {
            // 等待已接纳的写入，但从切换标签起就由新读取独占按钮。
            await _write;
            if (version != _version) return;
            var saved = await read(tag);
            if (version != _version) return;
            _saved = saved;
            _failed = Operation.None;
        }
#pragma warning disable CA1031 // 收藏状态读取失败可单独重试，已有作品列表保留。
        catch (Exception error)
        {
            if (version != _version) return;
            logger.LogWarning(error, "Saved tag state could not be read for {Tag}", tag);
            _failed = Operation.Read;
        }
#pragma warning restore CA1031
        finally
        {
            Complete(version);
        }
    }

    private void Complete(int version)
    {
        if (version != _version) return;
        _active = Operation.None;
        Changed?.Invoke();
    }

    private async Task WriteAsync(string tag, bool next)
    {
        var version = ++_version;
        _active = Operation.Write;
        _failed = Operation.None;
        Changed?.Invoke();
        try
        {
            await (next ? save(tag) : remove(tag));
            if (version == _version) _saved = next;
        }
#pragma warning disable CA1031 // 写入失败保留原收藏态；即使页面已经离开，仍须记录已接纳的写入失败。
        catch (Exception error)
        {
            logger.LogError(error, "Saved tag change failed for {Tag}", tag);
            if (version == _version) _failed = Operation.Write;
        }
#pragma warning restore CA1031
        finally
        {
            Complete(version);
        }
    }
}
