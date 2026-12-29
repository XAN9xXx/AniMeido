using System.Diagnostics;

namespace AniMeido.Desktop.Tests;

internal static class DesktopTestFiles
{
    // 所有者先结束业务操作。仅在 Windows 报告共享冲突时让出线程，持续占用和其他错误照常抛出。
    internal static async ValueTask DeleteAsync(string path)
    {
        const int sharingViolation = unchecked((int)0x80070020);
        var start = Stopwatch.GetTimestamp();
        while (true)
        {
            try { File.Delete(path); return; }
            catch (IOException error) when (error.HResult == sharingViolation
                && Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(1))
            {
                await Task.Delay(16);
            }
        }
    }
}
