using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Uno.UI.NativeElementHosting;
using Uno.UI.Xaml;
using Windows.Graphics;

namespace AniMeido.Plugin.Base.Services;

internal static class DesktopShellServices
{
    private const uint MonitorDefaultToNearest = 2;

    internal static nint GetWindowHandle(Window window)
        => WindowHelper.GetNativeWindow(window) is Win32NativeWindow native && native.Hwnd != 0
            ? native.Hwnd
            : throw new InvalidOperationException("Windows 窗口尚未就绪。");

    internal static RectInt32 GetWorkArea(nint handle)
    {
        var monitor = MonitorFromWindow(handle, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (monitor == 0 || !GetMonitorInfo(monitor, ref info))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        var work = info.Work;
        return new RectInt32(work.Left, work.Top, work.Right - work.Left, work.Bottom - work.Top);
    }

    internal static Task OpenPath(string path)
        => Task.Run(() => Process.Start(new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = true,
        })?.Dispose());

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
}
