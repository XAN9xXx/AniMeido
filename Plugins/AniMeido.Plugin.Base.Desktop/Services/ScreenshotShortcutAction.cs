using AniMeido.Contracts;
using AniMeido.Contracts.Desktop;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Views;

namespace AniMeido.Plugin.Base.Services;

public sealed class ScreenshotShortcutAction(
    ScreenshotArchiveService screenshots,
    ArchiveService archive,
    IAppWindowActivationService windowActivation,
    IPluginNavigator navigator) : IGlobalShortcutAction, IDisposable, IAsyncDisposable
{
    private const int VirtualKeyF12 = 0x7B;
    private readonly ScreenshotFeedback _feedback = new(id =>
    {
        windowActivation.ActivateMainWindow();
        navigator.Navigate(typeof(ArchivePage), id);
    });
    private volatile bool _enabled = true;
    private Task? _disposeTask;

    public string Id => "animeido.screenshot.capture";
    public int VirtualKey => VirtualKeyF12;
    public bool IsEnabled => _enabled;
    public bool SuppressInput => true;

    public void SetEnabled(bool enabled) => _enabled = enabled;

    public Task InitializeAsync(CancellationToken cancellationToken = default)
        => RefreshSettingsAsync(cancellationToken);

    private async Task<ScreenshotSettings> RefreshSettingsAsync(CancellationToken cancellationToken)
    {
        var settings = await archive.GetScreenshotSettingsAsync(cancellationToken);
        _enabled = settings.Enabled;
        return settings;
    }

    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_feedback.IsClosed, this);
        var settings = await RefreshSettingsAsync(cancellationToken);
        if (!settings.Enabled) return;

        try
        {
            var screenshot = await screenshots.CaptureAsync(cancellationToken);
            _feedback.Post(settings, screenshot, errorMessage: null);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException
            or IOException or UnauthorizedAccessException)
        {
            _feedback.Post(settings, screenshot: null, ex.Message);
        }
    }

    public void Dispose() => _ = DisposeAsync();

    public ValueTask DisposeAsync()
    {
        if (_disposeTask is null)
        {
            _enabled = false;
            _disposeTask = _feedback.CloseAsync();
        }
        return new(_disposeTask);
    }
}
