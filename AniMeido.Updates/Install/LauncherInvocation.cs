using System.Diagnostics;
using System.Globalization;

namespace AniMeido.Updates.Install;

/// <summary>桌面端与启动器的命令行约定。这里只组装进程参数，不等待或启动进程。</summary>
public sealed class LauncherInvocation
{
    private const string WaitOption = "--wait-pid";
    private readonly List<string> _forwarded;

    private LauncherInvocation(int? waitPid, List<string> forwarded)
    {
        WaitPid = waitPid;
        _forwarded = forwarded;
    }

    public int? WaitPid { get; }

    public static ProcessStartInfo CreateRestartInfo(string launcher, int callerPid)
        => StartInfo(launcher, [WaitOption, callerPid.ToString(CultureInfo.InvariantCulture)]);

    public static LauncherInvocation Parse(string[] args)
    {
        int? waitPid = null;
        var forwarded = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] != WaitOption)
            {
                forwarded.Add(args[i]);
                continue;
            }

            if (waitPid is not null || ++i >= args.Length || !int.TryParse(args[i], out var pid) || pid <= 0)
                throw new InstallException("--wait-pid 必须且只能指定一个有效的进程 ID。");
            waitPid = pid;
        }
        return new(waitPid, forwarded);
    }

    public ProcessStartInfo CreateAppStartInfo(string app) => StartInfo(app, _forwarded);

    private static ProcessStartInfo StartInfo(string path, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(path)!,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        return start;
    }
}
