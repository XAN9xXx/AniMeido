using AniMeido.Contracts.Notifications;
using Microsoft.Extensions.Logging;
using Microsoft.Windows.AppNotifications;
using System.Runtime.InteropServices;

namespace AniMeido.App.Services;

public sealed class WindowsAppNotificationService :
    IAppNotificationService,
    IAsyncDisposable
{
    private readonly ILogger<WindowsAppNotificationService> _logger;
    private readonly object _sync = new();
    private readonly NotificationActivationRouter _activations;
    private readonly IWindowsToastDelivery _delivery;
    private Task? _disposeTask;
    private AppNotificationManager? _manager;
    private bool _registered;
    private bool _disposed;

    public WindowsAppNotificationService(
        ILogger<WindowsAppNotificationService> logger,
        Func<Action, bool> enqueue)
        : this(logger, enqueue, new WindowsToastDelivery())
    {
    }

    internal WindowsAppNotificationService(
        ILogger<WindowsAppNotificationService> logger,
        Func<Action, bool> enqueue,
        IWindowsToastDelivery delivery)
    {
        ArgumentNullException.ThrowIfNull(enqueue);
        _logger = logger;
        _delivery = delivery;
        _activations = new NotificationActivationRouter(logger, enqueue);
    }

    public bool IsSupported { get; private set; }

    public bool NotificationsEnabled => IsSupported && _delivery.Enabled;

    public Task InitializeAsync(bool isolated)
        => InitializeAsync(isolated, RegisterWithWindows);

    internal Task InitializeAsync(bool isolated, Action register)
    {
        ObjectDisposedException.ThrowIf(_activations.IsClosed, this);
        // 独立数据目录不会隔离 Windows 的通知身份和排期，不能接管日常实例的提醒。
        if (isolated || _registered)
        {
            return Task.CompletedTask;
        }
        try
        {
            register();
            _registered = true;
            IsSupported = true;
        }
        catch (Exception ex) when (IsNotificationInfrastructureError(ex)
            || ex is DllNotFoundException or EntryPointNotFoundException or PlatformNotSupportedException)
        {
            IsSupported = false;
            _logger.LogWarning(
                ex,
                "Windows app notifications are unavailable.");
        }

        return Task.CompletedTask;
    }

    private void RegisterWithWindows()
    {
        WindowsNotificationRuntime.Initialize();
        var manager = AppNotificationManager.Default;
        manager.NotificationInvoked += OnNotificationInvoked;
        try
        {
            manager.Register();
            _manager = manager;
        }
        finally
        {
            if (_manager is null)
                DetachHandler(manager);
        }
    }

    private void DetachHandler(AppNotificationManager manager)
    {
        try
        {
            manager.NotificationInvoked -= OnNotificationInvoked;
        }
        catch (Exception ex) when (IsNotificationInfrastructureError(ex))
        {
            _logger.LogWarning(ex, "Unable to detach the Windows notification handler.");
        }
    }

    private void UnregisterFromWindows()
    {
        if (_manager is null) return;
        DetachHandler(_manager);
        if (_registered)
        {
            try { _manager.Unregister(); }
            catch (Exception ex) when (IsNotificationInfrastructureError(ex))
            {
                _logger.LogWarning(ex, "Unable to unregister Windows notifications during shutdown.");
            }
            _registered = false;
        }
        _manager = null;
    }

    public Task ScheduleAsync(
        AppNotificationRequest request,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (!NotificationsEnabled)
        {
            throw new InvalidOperationException("当前设备的通知不可用或已关闭。");
        }

        _delivery.Publish(request);
        return Task.CompletedTask;
    }

    public Task CancelAsync(
        string group,
        string tag,
        CancellationToken cancellationToken = default)
        => CancelAsync(new ToastTarget(group, tag), cancellationToken);

    public Task CancelGroupAsync(
        string group,
        CancellationToken cancellationToken = default)
        => CancelAsync(new ToastTarget(group), cancellationToken);

    private async Task CancelAsync(ToastTarget target, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsSupported) return;

        try
        {
            // 关闭新通知并不意味着系统里已没有待撤销的排期。
            await _delivery.RemoveAsync(target, cancellationToken);
        }
        catch (Exception ex) when (IsNotificationInfrastructureError(ex))
        {
            if (target.IsGroup)
                _logger.LogWarning(ex, "Unable to cancel Windows notification group {Group}.", target.Group);
            else
                _logger.LogWarning(ex, "Unable to cancel Windows notification {Group}/{Tag}.", target.Group, target.Tag);
        }
    }

    internal static bool IsNotificationInfrastructureError(Exception exception)
        => exception is COMException or SEHException or UnauthorizedAccessException or InvalidOperationException;

    public IDisposable RegisterActivationHandler(
        string category,
        Func<AppNotificationActivation, CancellationToken, Task> handler)
    {
        ObjectDisposedException.ThrowIf(_activations.IsClosed, this);
        return _activations.Register(category, handler);
    }

    public async Task OpenNotificationSettingsAsync()
        => await Windows.System.Launcher.LaunchUriAsync(
            new Uri("ms-settings:notifications"));

    private void OnNotificationInvoked(
        AppNotificationManager sender,
        AppNotificationActivatedEventArgs args)
    {
        if (!_activations.IsClosed)
            ReceiveActivation(args.Argument);
    }

    internal void ReceiveActivation(string arguments) => _activations.Receive(arguments);

    internal Task StopActivationsAsync() => _activations.StopAsync();

    public ValueTask DisposeAsync()
    {
        TaskCompletionSource completion;
        lock (_sync)
        {
            if (_disposeTask is not null)
            {
                return new ValueTask(_disposeTask);
            }

            _activations.StopAccepting();
            _disposed = true;
            IsSupported = false;
            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _disposeTask = completion.Task;
        }

        _ = DisposeCoreAsync(completion);
        return new ValueTask(completion.Task);
    }

    private async Task DisposeCoreAsync(TaskCompletionSource completion)
    {
        try
        {
            try
            {
                await _activations.DisposeAsync();
            }
            finally
            {
                UnregisterFromWindows();
            }
            completion.TrySetResult();
        }
#pragma warning disable CA1031 // 共享销毁任务向所有调用方传递同一次收尾结果。
        catch (Exception error)
        {
            completion.TrySetException(error);
        }
#pragma warning restore CA1031
    }
}
