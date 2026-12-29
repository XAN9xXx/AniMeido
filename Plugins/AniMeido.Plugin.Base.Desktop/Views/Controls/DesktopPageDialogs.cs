using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AniMeido.Plugin.Base.Views.Controls;

// 弹窗只属于打开它的那次访问。调用方可能没有传入页面令牌，离页后即使收到确认也不能继续写入。
internal sealed class DesktopPageDialogs(FrameworkElement owner, Func<CancellationToken?> currentVisit, Action? beforeShow = null)
{
    private ContentDialog? _active;

    internal bool IsOpen => _active is not null;

    internal void Hide() => _active?.Hide();

    internal async Task<ContentDialogResult> ShowAsync(ContentDialog dialog, CancellationToken token)
    {
        if (token.IsCancellationRequested || currentVisit() is not { } visit || owner.XamlRoot is not { } root || IsOpen)
            return ContentDialogResult.None;

        _active = dialog;
        try
        {
            beforeShow?.Invoke();
            dialog.XamlRoot = root;
            var result = await dialog.ShowAsync();
            return !token.IsCancellationRequested && currentVisit() == visit ? result : ContentDialogResult.None;
        }
        finally
        {
            _active = null;
        }
    }
}
