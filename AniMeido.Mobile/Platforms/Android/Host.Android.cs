using Android.App;
using Android.Content.PM;
using Android.Runtime;
using Android.Views;
using Uno.UI.Hosting;
using Uno.UI.Runtime.Android;

namespace AniMeido.Mobile;

[Application]
public sealed class AndroidHost(IntPtr handle, JniHandleOwnership ownership) : NativeApplication(handle, ownership)
{
    protected override UnoPlatformHost CreateHost() =>
        UnoPlatformHostBuilder.Create().App(() => new App()).UseAndroid().Build();
}

[Activity(MainLauncher = true, Exported = true, ConfigurationChanges = ConfigChanges.Orientation
    | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.KeyboardHidden | ConfigChanges.Density
    | ConfigChanges.UiMode, WindowSoftInputMode = Android.Views.SoftInput.AdjustResize)]
public sealed partial class MainActivity : ApplicationActivity
{
    internal MobileShell? DetailSheet { get; set; }

    private TaskCompletionSource<bool>? _notificationPermission;
    internal Task<bool> RequestPlanNotificationsAsync()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33) ||
            CheckSelfPermission(Android.Manifest.Permission.PostNotifications) == Permission.Granted)
            return Task.FromResult(true);
        if (_notificationPermission != null) return _notificationPermission.Task;
        var pending = _notificationPermission = new(TaskCreationOptions.RunContinuationsAsynchronously);
        RequestPermissions([Android.Manifest.Permission.PostNotifications], 738);
        return pending.Task;
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode != 738) return;
        _notificationPermission?.TrySetResult(grantResults.Length == 1 && grantResults[0] == Permission.Granted);
        _notificationPermission = null;
    }

    protected override void OnDestroy()
    {
        _notificationPermission?.TrySetResult(false);
        _notificationPermission = null;
        _document?.TrySetResult(null);
        _document = null;
        base.OnDestroy();
    }

    protected override void OnResume()
    {
        base.OnResume();
        (Microsoft.UI.Xaml.Application.Current as App)?.OnForeground();
    }

    public override bool DispatchTouchEvent(MotionEvent? e)
    {
        if (e == null || DetailSheet is not {} sheet) return base.DispatchTouchEvent(e!);
        var route = sheet.RouteSheetTouch(e);
        if (route == SheetTouchRoute.Pass) return base.DispatchTouchEvent(e);
        if (route == SheetTouchRoute.Claim)
        {
            // 正文或按钮已收到 DOWN；接管拖动时按 Android 手势协议取消原接收者。
            using var cancel = MotionEvent.Obtain(e);
            cancel!.Action = MotionEventActions.Cancel;
            base.DispatchTouchEvent(cancel);
        }
        return true;
    }
}
