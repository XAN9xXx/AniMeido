namespace AniMeido.Plugin.Base.Services;

// 只在页面的 UI 线程上使用。读取、弹窗和确认后的保存是一整次操作，重复点击直接忽略，不排队重放。
internal sealed class PageActionGate
{
    private bool _active;

    internal async Task RunAsync(Func<Task> action)
    {
        if (_active) return;
        _active = true;
        try { await action(); }
        finally { _active = false; }
    }
}
