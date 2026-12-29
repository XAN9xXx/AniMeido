using AniMeido.Tests;
using Xunit;

namespace AniMeido.Desktop.Tests;

[Trait("Category", "Mechanism")]
public sealed class DesktopSkiaWindowWiringTests
{
    [Theory]
    [InlineData("AniMeido.Desktop/Services/TitleBarHelper.cs", "window.AppWindow.SetIcon(iconPath)")]
    public void SkiaUsesTheWindowOwnedAppWindow(string path, string expected)
    {
        var source = TestBuild.ReadSource(path);
        Assert.Contains(expected, source);
    }

    [Fact]
    public void SkiaActivationRetainsTheRealNativeWindowForTrayAndShortcuts()
    {
        var service = TestBuild.ReadSource("AniMeido.Desktop/Services/AppWindowActivationService.cs");
        Assert.Contains("DesktopNativeWindow.GetHandle(window)", service);
        Assert.Contains("DesktopNativeWindow.Hide(_windowHandle)", service);
        Assert.Contains("DesktopNativeWindow.Show(_windowHandle)", service);
        var native = TestBuild.ReadSource("AniMeido.Desktop/Services/DesktopNativeWindow.cs");
        Assert.Contains("WindowHelper.GetNativeWindow(window)", native);
        Assert.Contains("Win32NativeWindow", native);
        Assert.Contains(".Hwnd", native);
        Assert.Contains("IsIconic", native);
        Assert.Contains("ShowWindow", native);
    }

    [Fact]
    public void SkiaPluginPickerUsesTheUnoNativeFilePickerAndKeepsItsPackageFilter()
    {
        var source = TestBuild.ReadSource("AniMeido.Desktop/Views/AppSettingsPage.xaml.cs");
        Assert.Contains("using Windows.Storage.Pickers;", source);
        Assert.Contains("new FileOpenPicker();", source);
        Assert.Contains("picker.FileTypeFilter.Add(\".animeido-plugin\")", source);
        Assert.Contains("IsCurrent(visit)", source);
    }

    [Fact]
    public void ShellConnectsWindowClosingToTrayShutdownAndFinalClose()
    {
        var source = TestBuild.ReadSource("AniMeido.Desktop/App.xaml.cs");
        Assert.Contains("closeRequested: OnMainAppWindowClosing", source);
        Assert.Contains("args.Handled = true", source);
        Assert.Contains("Closed += OnClosed", TestBuild.ReadSource("AniMeido.Desktop/MainWindow.xaml.cs"));
        Assert.Contains(".HideMainWindow()", source);
        Assert.Contains("StopApplicationServicesAsync(provider, restorePreparation)", source);
        Assert.Contains("Log.CloseAndFlush()", source);
        Assert.Contains("_window?.QueueFinalClose()", source);
    }

    [Fact]
    public void DesktopShellOwnsItsNavigationTemplateAndWindow()
    {
        var source = TestBuild.ReadSource("AniMeido.Desktop/MainWindow.xaml.cs");
        Assert.Contains("TitleBarHelper.UpdateButtonColors(AppWindow,", source);
        Assert.DoesNotContain("VisualTreeHelper", source);
        Assert.DoesNotContain("ApplyToSubtree", source);
        Assert.DoesNotContain("NavigationView", TestBuild.ReadSource("AniMeido.Desktop/MainWindow.xaml"));
    }

    [Fact]
    public void NavigationUsesNeutralFeedbackForAllSelectedStatesAndSmoothBackgrounds()
    {
        var window = System.Xml.Linq.XDocument.Parse(TestBuild.ReadSource("AniMeido.Desktop/Themes/DesktopShellResources.xaml"));
        foreach (var state in new[] { "PointerOver", "Pressed" })
        {
            Assert.Contains(window.Descendants().SelectMany(element => element.Attributes()), attribute =>
                attribute.Value == "{ThemeResource DesktopNavigationSelected" + state + "Brush}");
        }
        Assert.Contains("DesktopButtonSurfaceMotion.Enable", TestBuild.ReadSource("AniMeido.Desktop/Themes/DesktopShellResources.xaml"));
    }

    [Theory]
    [InlineData("AniMeido.Desktop/MainWindow.xaml.cs", "_migrationBackupDirectory")]
    [InlineData("AniMeido.Desktop/Views/AppSettingsPage.Updates.cs", "directory")]
    public void BackupFolderActionsUseTheWindowsShellOnSkia(string path, string argument)
    {
        Assert.Contains($"await DesktopNativeWindow.OpenFolderAsync({argument})", TestBuild.ReadSource(path));
        var native = TestBuild.ReadSource("AniMeido.Desktop/Services/DesktopNativeWindow.cs");
        Assert.Contains("UseShellExecute = true", native);
    }
}
