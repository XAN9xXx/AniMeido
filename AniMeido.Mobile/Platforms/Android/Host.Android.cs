using Android.App;
using Android.Content.PM;
using Android.Runtime;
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
public sealed class MainActivity : ApplicationActivity { }
