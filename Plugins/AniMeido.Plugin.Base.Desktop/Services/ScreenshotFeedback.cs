using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Views;
using Microsoft.UI.Dispatching;

namespace AniMeido.Plugin.Base.Services;

internal sealed class ScreenshotFeedback(Action<string> openScreenshot)
{
    private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();
    private readonly HashSet<CaptureFeedbackWindow> _windows = [];

    internal bool IsClosed { get; private set; }

    internal void Post(ScreenshotSettings settings, AnimeScreenshot? screenshot, string? errorMessage)
    {
        if (IsClosed) return;
        _dispatcher.TryEnqueue(() =>
        {
            // 快捷键可能在捕获完成后、提示真正出队前停用并释放。
            if (IsClosed) return;
            if (screenshot is not null && settings.SoundEnabled) ScreenshotSound.Play();
            if (!settings.PopupEnabled) return;

            var window = new CaptureFeedbackWindow(screenshot, errorMessage, () =>
            {
                if (screenshot is not null) openScreenshot(screenshot.ScreenshotId);
            });
            _windows.Add(window);
            window.Closed += (_, _) => _windows.Remove(window);
            window.ShowWithoutActivation();
        });
    }

    internal Task CloseAsync()
    {
        if (IsClosed) return Task.CompletedTask;
        IsClosed = true;
        if (_dispatcher.HasThreadAccess)
        {
            CloseWindows();
            return Task.CompletedTask;
        }

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_dispatcher.TryEnqueue(() =>
        {
            try { CloseWindows(); completion.SetResult(); }
#pragma warning disable CA1031 // 把界面线程的关闭结果交还给真实释放等待。
            catch (Exception error) { completion.SetException(error); }
#pragma warning restore CA1031
        }))
        {
            completion.SetException(new InvalidOperationException("截图提示窗口的界面线程已停止。"));
        }
        return completion.Task;
    }

    private void CloseWindows()
    {
        foreach (var window in _windows.ToArray()) window.Close();
        _windows.Clear();
    }
}
