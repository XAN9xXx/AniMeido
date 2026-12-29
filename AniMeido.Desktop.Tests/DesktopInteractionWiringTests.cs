using AniMeido.Tests;
using System.Xml.Linq;
using Xunit;

namespace AniMeido.Desktop.Tests;

[Trait("Category", "Mechanism")]
public sealed class DesktopInteractionWiringTests
{
    [Theory]
    [InlineData("DesktopCardHoverBrush")]
    [InlineData("DesktopCardPressedBrush")]
    [InlineData("DesktopSelectionHoverBrush")]
    [InlineData("DesktopSelectionPressedBrush")]
    public void InteractiveSurfacesHaveSeparateStateResources(string key)
    {
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var document = XDocument.Load(Path.Combine(TestBuild.RepositoryRoot, "AniMeido.Desktop/Themes/DesktopThemeResources.xaml"));
        Assert.Single(document.Root!.Elements(), element => (string?)element.Attribute(xaml + "Key") == key);
    }

    [Fact]
    public void ThemeChangesDoNotTraverseOrRewriteFrameworkTemplates()
    {
        var source = Read("ThemeService.cs")
            + File.ReadAllText(Path.Combine(TestBuild.RepositoryRoot, "AniMeido.Desktop/Themes/DesktopThemeAliases.cs"))
            + File.ReadAllText(Path.Combine(TestBuild.RepositoryRoot, "AniMeido.Desktop/Themes/DesktopThemeLayer.cs"));
        Assert.DoesNotContain("ApplyExpanderHeaderAppearance", source);
        Assert.DoesNotContain("VisualTreeHelper", source);
        Assert.DoesNotContain("Storyboard.SetTarget", source);
        Assert.DoesNotContain("FindTemplateGrid", source);
        Assert.Contains("DesktopPresentationPreferences.NotifyAppearanceChanged()", source);
    }

    [Fact]
    public void ExplicitRolesSubscribeOnlyWhileTheirElementsAreLoaded()
    {
        var source = Read("DesktopElementAppearance.cs");
        Assert.Contains("element.Loaded +=", source);
        Assert.Contains("element.Unloaded +=", source);
        Assert.Contains("AppearanceChanged +=", source);
        Assert.Contains("AppearanceChanged -=", source);
        Assert.DoesNotContain("VisualTreeHelper", source);
    }

    private static string Read(string file) => File.ReadAllText(Path.Combine(TestBuild.RepositoryRoot, "AniMeido.Desktop/Services", file));
}
