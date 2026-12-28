using AniMeido.Contracts.Desktop;
using AniMeido.Contracts.Playback;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Desktop.Tests;

internal sealed class HeadlessScreenshots :
    IForegroundWindowCaptureService, IActiveAnimePlaybackContextProvider, IScreenshotRecycleBin, IAppWindowActivationService
{
    internal Func<CancellationToken, Task<ForegroundWindowCapture>> Capture { get; set; } =
        _ => throw new Xunit.Sdk.XunitException("页面测试不应调用实际截图。");

    internal int Captures { get; private set; }
    internal int Activations { get; private set; }
    public bool IsSupported => true;

    internal ScreenshotArchiveService CreateService(ArchiveService archive) => new(archive, this, this, this);

    public Task<ForegroundWindowCapture> CaptureAsync(CancellationToken cancellationToken = default)
    {
        Captures++;
        return Capture(cancellationToken);
    }

    public Task<ActiveAnimePlaybackContext?> GetActiveContextAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<ActiveAnimePlaybackContext?>(null);

    public void MoveToRecycleBin(string path)
        => throw new Xunit.Sdk.XunitException("页面测试不应访问系统回收站。");

    public void ActivateMainWindow() => Activations++;
}
