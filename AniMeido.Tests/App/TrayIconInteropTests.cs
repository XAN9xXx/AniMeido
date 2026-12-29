using AniMeido.App.Services;
using System.Reflection;
using System.Runtime.InteropServices;

namespace AniMeido.Tests;

public sealed class TrayIconInteropTests
{
    [Theory]
    [InlineData(1, 0, "open")]
    [InlineData(2, 0, "exit")]
    [InlineData(0, 0, null)]
    [InlineData(3, 0, null)]
    [InlineData(0xffff, 0, null)]
    [InlineData(0x10002, 0, null)] // 加速键的低位恰好等于退出编号
    [InlineData(2, 123, null)]     // 控件通知
    [Trait("Category", "Mechanism")]
    public void OnlyKnownPopupMenuCommandsCanQueueATrayAction(int command, int sender, string? expected)
    {
        var queued = new List<Action>();
        var calls = new List<string>();
        var session = new TrayIconSession(() => calls.Add("open"), () => calls.Add("exit"), () => calls.Add("lost"));
        session.MarkReady();
        var tray = new TrayIconWindow(session, queued.Add);
        // 直接调用本轮会话的窗口过程，不创建系统托盘窗口。
        var dispatch = typeof(TrayIconWindow).GetMethod("WindowProc", BindingFlags.NonPublic | BindingFlags.Instance)!
            .CreateDelegate<Func<nint, uint, nuint, nint, nint>>(tray);

        const uint wmCommand = 0x0111;
        dispatch(0, wmCommand, (nuint)command, sender);
        Assert.Empty(calls);
        if (expected is null) Assert.Empty(queued);
        else
        {
            Assert.Single(queued)();
            Assert.Equal(expected, Assert.Single(calls));
        }
    }

    [Theory]
    [InlineData("RegisterClassEx")]
    [InlineData("CreateWindowEx")]
    [InlineData("LoadIcon")]
    [InlineData("GetMessage")]
    [InlineData("ShellNotifyIcon")]
    [InlineData("RegisterWindowMessage")]
    [InlineData("ChangeWindowMessageFilterEx")]
    [Trait("Category", "Mechanism")]
    // 托盘失败路径使用 GetLastWin32Error；运行库必须先保存对应调用的错误码。
    public void ReportedNativeFailures_PreserveTheirOwnWin32Error(string methodName)
    {
        var method = typeof(TrayIconWindow).GetMethod(
            methodName,
            BindingFlags.NonPublic | BindingFlags.Static);

        var import = Assert.IsType<DllImportAttribute>(
            method?.GetCustomAttribute<DllImportAttribute>());

        Assert.True(import.SetLastError);
    }

    [Fact]
    [Trait("Category", "Mechanism")]
    // 检查的就是私有 P/Invoke 声明和 Unicode 入口，不实际创建托盘图标。
    public void ShellNotifyIcon_UsesUnicodeWin32EntryPoint()
    {
        var method = typeof(TrayIconWindow).GetMethod(
            "ShellNotifyIcon",
            BindingFlags.NonPublic | BindingFlags.Static);

        var import = Assert.IsType<DllImportAttribute>(
            method?.GetCustomAttribute<DllImportAttribute>());
        Assert.Equal("shell32.dll", import.Value);
        Assert.Equal("Shell_NotifyIconW", import.EntryPoint);
        Assert.True(import.ExactSpelling);
    }

    [Fact]
    [Trait("Category", "Mechanism")]
    public void TaskbarMessageRegistration_UsesTheUnicodeEntryPoint()
    {
        var method = typeof(TrayIconWindow).GetMethod(
            "RegisterWindowMessage", BindingFlags.NonPublic | BindingFlags.Static);
        var import = Assert.IsType<DllImportAttribute>(method?.GetCustomAttribute<DllImportAttribute>());
        Assert.Equal("RegisterWindowMessageW", import.EntryPoint);
        Assert.True(import.ExactSpelling);
        Assert.Equal(CharSet.Unicode, import.CharSet);
    }
}
