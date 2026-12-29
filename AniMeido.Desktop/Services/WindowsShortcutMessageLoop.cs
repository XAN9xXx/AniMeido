using Microsoft.Extensions.Logging;
using System.Runtime.InteropServices;

namespace AniMeido.App.Services;

internal enum ShortcutKeyChange { Down, Up, Other }

internal interface IShortcutMessageLoop
{
    // 在监听线程上建立消息队列，返回供关闭线程唤醒它的操作。
    Action CreateQueue();
    void Run(Func<int, ShortcutKeyChange, bool> dispatch, CancellationToken shutdown);
}

internal sealed class WindowsShortcutMessageLoop(ILogger logger) : IShortcutMessageLoop
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const uint WmQuit = 0x0012;
    private const uint LlkhfInjected = 0x00000010;

    public Action CreateQueue()
    {
        PeekMessage(out _, 0, 0, 0, 0);
        var threadId = GetCurrentThreadId();
        return () => PostThreadMessage(threadId, WmQuit, 0, 0);
    }

    public void Run(Func<int, ShortcutKeyChange, bool> dispatch, CancellationToken shutdown)
    {
        nint hook = 0;
        LowLevelKeyboardProc callback = OnKeyboardInput;
        try
        {
            hook = SetWindowsHookEx(WhKeyboardLl, callback, GetModuleHandle(null), 0);
            if (hook == 0)
            {
                logger.LogWarning(
                    "Unable to install global shortcut hook. Win32={Error}.",
                    Marshal.GetLastWin32Error());
                return;
            }

            while (!shutdown.IsCancellationRequested && GetMessage(out _, 0, 0, 0) > 0)
            {
            }
        }
        finally
        {
            if (hook != 0) UnhookWindowsHookEx(hook);
            // 原生端只保存函数指针。解绑之前必须一直持有托管委托。
            GC.KeepAlive(callback);
        }

        nint OnKeyboardInput(int code, nuint wParam, nint lParam)
        {
            if (code < 0 || shutdown.IsCancellationRequested)
                return CallNextHookEx(hook, code, wParam, lParam);

            var data = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
            if ((data.Flags & LlkhfInjected) != 0)
                return CallNextHookEx(hook, code, wParam, lParam);

            var change = unchecked((int)wParam) switch
            {
                WmKeyUp or WmSysKeyUp => ShortcutKeyChange.Up,
                WmKeyDown or WmSysKeyDown => ShortcutKeyChange.Down,
                _ => ShortcutKeyChange.Other,
            };
            return dispatch((int)data.VirtualKey, change) ? 1 : CallNextHookEx(hook, code, wParam, lParam);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct KbdLlHookStruct
    {
        public readonly uint VirtualKey;
        public readonly uint ScanCode;
        public readonly uint Flags;
        public readonly uint Time;
        public readonly nuint ExtraInfo;
    }

    private delegate nint LowLevelKeyboardProc(
        int code,
        nuint wParam,
        nint lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookEx(
        int hookId,
        LowLevelKeyboardProc callback,
        nint module,
        uint threadId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(
        nint hook,
        int code,
        nuint wParam,
        nint lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessage(
        out NativeMessage message,
        nint window,
        uint minimum,
        uint maximum);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessage(
        out NativeMessage message,
        nint window,
        uint minimum,
        uint maximum,
        uint remove);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessage(
        uint threadId,
        uint message,
        nuint wParam,
        nint lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? moduleName);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativeMessage
    {
        public readonly nint HWnd;
        public readonly uint Message;
        public readonly nuint WParam;
        public readonly nint LParam;
        public readonly uint Time;
        public readonly int PointX;
        public readonly int PointY;
    }
}
