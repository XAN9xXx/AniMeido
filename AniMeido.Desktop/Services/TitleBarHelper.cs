using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.UI;

namespace AniMeido.App.Services;

public static class TitleBarHelper
{
    /// <summary>设置 Alt+Tab 窗口图标。</summary>
    public static void SetWindowIcon(Window window)
    {
        var iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "icon.ico");
        if (!System.IO.File.Exists(iconPath)) return;

        window.AppWindow.SetIcon(iconPath);
    }

    internal static void Apply(AppWindow appWindow, DesktopVisualStyle style, ElementTheme theme)
    {
        var titleBar = appWindow.TitleBar;
        titleBar.PreferredHeightOption = style == DesktopVisualStyle.Fluent10
            ? TitleBarHeightOption.Standard : TitleBarHeightOption.Tall;
        titleBar.ButtonBackgroundColor = titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

        var isLightTheme = theme == ElementTheme.Light ||
            (theme == ElementTheme.Default && Application.Current.RequestedTheme == ApplicationTheme.Light);

        var foreground = isLightTheme ? Colors.Black : Colors.White;
        titleBar.ButtonForegroundColor = foreground;
        titleBar.ButtonHoverForegroundColor = foreground;
        titleBar.ButtonPressedForegroundColor = Colors.Gray;
        titleBar.ButtonHoverBackgroundColor = isLightTheme
            ? Color.FromArgb(0x20, 0, 0, 0)
            : Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF);
        titleBar.ButtonPressedBackgroundColor = isLightTheme
            ? Color.FromArgb(0x30, 0, 0, 0)
            : Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF);
    }
}
