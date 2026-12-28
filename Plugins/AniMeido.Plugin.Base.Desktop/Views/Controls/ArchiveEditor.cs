using Microsoft.UI.Xaml.Controls;

namespace AniMeido.Plugin.Base.Views.Controls;

internal static class ArchiveEditor
{
    // 只有保存成功才关闭编辑器。系统或页面强制收起对话框时，已确认的保存仍由调用方等待。
    internal static void SaveOnPrimary(ContentDialog dialog, Func<bool> isCurrent, Func<Task<bool>> save)
    {
        var busy = false;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            if (busy || !isCurrent()) { args.Cancel = true; return; }
            busy = true;
            var deferral = args.GetDeferral();
            dialog.IsPrimaryButtonEnabled = false;
            try { args.Cancel = !await save(); }
            finally { busy = false; dialog.IsPrimaryButtonEnabled = true; deferral.Complete(); }
        };
    }
}
