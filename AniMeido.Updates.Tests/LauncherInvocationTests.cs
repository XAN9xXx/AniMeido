using AniMeido.Updates.Install;
using Xunit;

namespace AniMeido.Updates.Tests;

public sealed class LauncherInvocationTests
{
    [Fact]
    public void RestartWaitsForTheCallerWithoutLeakingItsPidToTheNewApp()
    {
        using var temp = new TemporaryDirectory();
        var launcher = Path.Combine(temp.Root, "AniMeido.exe");
        var restart = LauncherInvocation.CreateRestartInfo(launcher, 1234);

        Assert.Equal(launcher, restart.FileName);
        Assert.Equal(temp.Root, restart.WorkingDirectory);
        Assert.False(restart.UseShellExecute);
        Assert.Equal(["--wait-pid", "1234"], restart.ArgumentList);

        var request = LauncherInvocation.Parse([.. restart.ArgumentList]);
        Assert.Equal(1234, request.WaitPid);
        var app = InstallLayout.ExecutablePath(temp.Root, "2.3.0");
        var start = request.CreateAppStartInfo(app);
        Assert.Equal(app, start.FileName);
        Assert.Equal(Path.GetDirectoryName(app), start.WorkingDirectory);
        Assert.False(start.UseShellExecute);
        Assert.Empty(start.ArgumentList);
    }

    [Fact]
    public void AppArgumentsKeepTheirOrderAndBoundariesAroundTheLauncherOption()
    {
        var request = LauncherInvocation.Parse(
            ["", "two words", "--wait-pid", "45", "--flag", "引号\\\"和空格 ", "--wait-pid=6"]);
        Assert.Equal(45, request.WaitPid);
        using var temp = new TemporaryDirectory();
        var start = request.CreateAppStartInfo(InstallLayout.ExecutablePath(temp.Root, "2.2.0"));

        Assert.Equal(["", "two words", "--flag", "引号\\\"和空格 ", "--wait-pid=6"], start.ArgumentList);
        Assert.Null(LauncherInvocation.Parse(["--WAIT-PID", "42"]).WaitPid);
    }

    [Theory]
    [InlineData("--wait-pid")]
    [InlineData("--wait-pid", "")]
    [InlineData("--wait-pid", "0")]
    [InlineData("--wait-pid", "-1")]
    [InlineData("--wait-pid", "2147483648")]
    [InlineData("--wait-pid", "12", "--wait-pid", "13")]
    public void WaitPidMustBeAPositiveIntegerSpecifiedOnce(params string[] args)
        => Assert.Throws<InstallException>(() => LauncherInvocation.Parse(args));

    [Fact]
    public void LayoutIdentifiesTheParentVersionWithoutRequiringStateOrAnExistingFile()
    {
        using var temp = new TemporaryDirectory();
        const string version = "2.3.0-preview.1+build.5";
        var path = InstallLayout.ExecutablePath(temp.Root, version);

        Assert.Equal((temp.Root, version), InstallLayout.LocateVersion(path));
        Assert.Null(InstallLayout.LocateVersion(Path.Combine(temp.Root, "app-2.3.0.staging", InstallLayout.AppFileName)));
        Assert.Null(InstallLayout.LocateVersion(Path.Combine(temp.Root, "debug", InstallLayout.AppFileName)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(temp.Root));
    }
}
