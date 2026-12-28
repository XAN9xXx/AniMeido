using System.Text.RegularExpressions;

namespace AniMeido.Tests;

[Trait("Category", "Mechanism")]
public sealed class TrayIconRecoveryWiringTests
{
    [Fact]
    public void BroadcastRecoveryIsAllowedForTheTopLevelWindowBeforeTheSessionIsReady()
    {
        var source = ReadSource("Services", "TrayIconWindow.cs");
        Assert.Matches(@"_taskbarCreatedMessage\s*=\s*RegisterWindowMessage\(\s*""TaskbarCreated""\s*\)", source);
        var run = MethodBody(source, "Run");
        var create = Regex.Match(run, @"_window\s*=\s*CreateWindowEx\((?<arguments>.*?)\)\s*;", RegexOptions.Singleline);
        Assert.True(create.Success);
        var arguments = create.Groups["arguments"].Value.Split(',').Select(argument => argument.Trim()).ToArray();
        Assert.Equal(12, arguments.Length);
        Assert.Equal("0", arguments[8]);

        var filter = Regex.Match(run,
            @"ChangeWindowMessageFilterEx\(\s*_window\s*,\s*_taskbarCreatedMessage\s*,\s*MsgfltAllow\s*,\s*0\s*\)");
        var ready = Regex.Match(run, @"\bsession\.MarkReady\(\s*\)");
        Assert.True(filter.Success && filter.Index > create.Index);
        Assert.True(ready.Success && ready.Index > filter.Index);
    }

    [Fact]
    public void BroadcastForTheRunningWindowReaddsTheIconAndContainsRecoveryFailures()
    {
        var source = ReadSource("Services", "TrayIconWindow.cs");
        var window = MethodBody(source, "WindowProc");
        var recovery = Regex.Match(window, @"HandleTaskbarCreated\(\s*session\s*\)");
        Assert.True(recovery.Success);
        var route = window[..recovery.Index];
        Assert.Contains("_taskbarCreatedMessage", route, StringComparison.Ordinal);
        Assert.Matches(@"(?:window\s*==\s*_window|_window\s*==\s*window)", route);
        Assert.Contains("session.IsRunning", route, StringComparison.Ordinal);
        Assert.Contains("session.InvokeOpen", window, StringComparison.Ordinal);
        Assert.Contains("session.InvokeExit", window, StringComparison.Ordinal);

        var handle = MethodBody(source, "HandleTaskbarCreated");
        Assert.Matches(@"!\s*ShellNotifyIcon\(\s*NimAdd\s*,\s*ref\s+\w+\s*\)", handle);
        var caught = handle.IndexOf("catch", StringComparison.Ordinal);
        var failed = handle.IndexOf("session.RecordFailure(", StringComparison.Ordinal);
        var quit = handle.IndexOf("PostQuitMessage(", StringComparison.Ordinal);
        Assert.True(caught >= 0 && failed > caught && quit > failed);
        Assert.DoesNotMatch(@"\bthrow\b", handle[caught..]);
    }

    [Fact]
    public void ShellWiresTrayStartupSettingsAndWindowVisibilityToTheSamePreference()
    {
        // 不构造真实 App：启动器身份、系统通知和主窗口不属于隔离测试实例。
        var source = ReadSource("App.xaml.cs");
        Assert.Contains("CanHideOnClose", MethodBody(source, "TryHideInTray"), StringComparison.Ordinal);
        Assert.Contains("RestoreAsync(", MethodBody(source, "InitializeApplicationAsync"), StringComparison.Ordinal);
        Assert.Contains("SetEnabledAsync(", MethodBody(source, "SetKeepInTrayOnCloseAsync"), StringComparison.Ordinal);
    }

    private static string ReadSource(params string[] relative)
    {
        var path = Path.Combine(new[] { AppDataRootsTests.RepositoryRoot, "AniMeido.Desktop" }.Concat(relative).ToArray());
        return Regex.Replace(File.ReadAllText(path), @"//[^\r\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);
    }

    private static string MethodBody(string source, string name)
    {
        var method = Regex.Match(source,
            @"\b(?:private|internal|public)\s+(?:(?:async|static)\s+)*[\w<>?]+\s+" + Regex.Escape(name)
            + @"\s*\([^)]*\)\s*\{", RegexOptions.Singleline);
        Assert.True(method.Success, $"Method not found: {name}");
        var start = method.Index + method.Length;
        var depth = 1;
        for (var index = start; index < source.Length; index++)
        {
            if (source[index] == '{')
                depth++;
            else if (source[index] == '}' && --depth == 0)
                return source[start..index];
        }
        throw new InvalidOperationException($"Method has no closing brace: {name}");
    }
}
