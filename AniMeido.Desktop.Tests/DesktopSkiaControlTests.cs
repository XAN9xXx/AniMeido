using System.Xml.Linq;
using Xunit;

namespace AniMeido.Desktop.Tests;

[Trait("Category", "Mechanism")]
public sealed class DesktopSkiaControlTests
{
    [Fact]
    public void ControlsUseSupportedDefaultsForSingleSelectionAndImmediateScrolling()
    {
        var document = XDocument.Load(Find("Themes/DesktopThemeResources.xaml"));
        Assert.DoesNotContain(document.Descendants().Attributes(), attribute =>
            attribute.Name.LocalName == "IsDeferredScrollingEnabled");
        var segments = document.Descendants().Single(element =>
            (string?)element.Attribute(XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml")) == "DesktopSegmentsStyle");
        Assert.DoesNotContain(segments.Elements(), setter => (string?)setter.Attribute("Property") == "SelectionMode");
    }

    [Fact]
    public void ToggleStatesHaveOneOwnerAndDoNotRestartTheDragUsingVisualTransitions()
    {
        var document = XDocument.Load(Find("Themes/DesktopThemeResources.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var template = document.Descendants().Single(e => (string?)e.Attribute(x + "Key") == "DesktopSwitchTemplate");
        var surface = Assert.Single(template.Elements());
        Assert.Equal("DesktopSwitchSurface", surface.Name.LocalName);
        var states = Assert.Single(surface.Descendants(), e => (string?)e.Attribute(x + "Name") == "ToggleStates");
        Assert.Equal(new[] { "Off", "Dragging", "On" }, states.Elements().Select(e => (string?)e.Attribute(x + "Name")));
        Assert.DoesNotContain(states.Descendants(), e => e.Name.LocalName == "VisualTransition");
        Assert.DoesNotContain(document.Descendants().Attributes(), attribute => attribute.Name.LocalName == "GeneratedDuration");
    }

    [Fact]
    public void ReturningToTheWindowRechecksTheSupportedMotionPreference()
    {
        var service = File.ReadAllText(Find("Services/ThemeService.cs"));
        var window = File.ReadAllText(Find("MainWindow.xaml.cs"));
        Assert.DoesNotContain("AnimationsEnabledChanged", service);
        Assert.Contains("RefreshSystemMotionPreference", window);
    }

    private static string Find(string file)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "AniMeido.slnx")))
                return Path.Combine(directory.FullName, "AniMeido.Desktop", file);
        throw new DirectoryNotFoundException("找不到 AniMeido.slnx。");
    }
}
