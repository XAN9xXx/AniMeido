using AniMeido.Tests;
using Xunit;

namespace AniMeido.Desktop.Tests;

[Trait("Category", "Mechanism")]
public sealed class DesktopSkiaShellWiringTests
{
    [Fact]
    public void ScreenshotFeedbackUsesImplementedMoveAndResizeMethods()
    {
        var source = TestBuild.ReadSource("Plugins/AniMeido.Plugin.Base.Desktop/Views/CaptureFeedbackWindow.cs");
        Assert.Contains("DesktopShellServices.GetWindowHandle(this)", source);
        Assert.Contains("DesktopShellServices.GetWorkArea(handle)", source);
        Assert.Contains("AppWindow.Move(", source);
        Assert.Contains("AppWindow.Resize(", source);
        Assert.Contains("AppWindow.Show(activateWindow: false)", source);
        var shell = TestBuild.ReadSource("Plugins/AniMeido.Plugin.Base.Desktop/Services/DesktopShellServices.cs");
        Assert.Contains("MonitorFromWindow(handle, MonitorDefaultToNearest)", shell);
        Assert.Contains("GetMonitorInfo(monitor, ref info)", shell);
    }

    [Fact]
    public void FilesAndFoldersUseTheWindowsShellOnSkia()
    {
        var archive = TestBuild.ReadSource("Plugins/AniMeido.Plugin.Base.Desktop/Views/ArchivePage.Screenshots.cs");
        Assert.Contains("DesktopShellServices.OpenPath(item.FilePath)", archive);
        var settings = TestBuild.ReadSource("Plugins/AniMeido.Plugin.Base.Desktop/Views/DataManagementSettingsPage.xaml.cs");
        Assert.Contains("OpenDirectoryAsync(Path.GetDirectoryName(_paths.DatabasePath)!", settings);
        Assert.Contains("OpenDirectoryAsync(_paths.BackupDirectory)", settings);
        Assert.Contains("OpenDirectoryAsync(_paths.LogDirectory)", settings);
        Assert.Contains("DesktopShellServices.OpenPath(path)", settings);
        var shell = TestBuild.ReadSource("Plugins/AniMeido.Plugin.Base.Desktop/Services/DesktopShellServices.cs");
        Assert.Contains("UseShellExecute = true", shell);
        Assert.Contains("FileName = path", shell);
    }


    [Fact]
    public void FeedbackPickerUsesTheSkiaFileDialogWithoutPassingANativeHandleAsAWindowId()
    {
        var source = TestBuild.ReadSource("Plugins/AniMeido.Plugin.Base.Desktop/Views/FeedbackSettingsPage.xaml.cs");
        Assert.DoesNotContain("InitializeWithWindow", source);
        Assert.Contains("PickSingleFileAsync()", source);
    }
}
