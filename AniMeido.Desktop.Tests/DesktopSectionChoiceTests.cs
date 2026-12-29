using AniMeido.Tests;
using System.Xml.Linq;
using Xunit;

namespace AniMeido.Desktop.Tests;

[Trait("Category", "Mechanism")]
public sealed class DesktopSectionChoiceTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    private const string Filled = "DesktopSectionChoices";
    private const string Underlined = "DesktopWindowsSectionNavigation";

    [Theory]
    [InlineData(Filled)]
    [InlineData(Underlined)]
    public void BothTemplatesPreserveNativeToggleSemanticsAndUnboundedContent(string resource)
    {
        var template = ReadTemplate(resource);
        Assert.Equal("ToggleButton", (string?)template.Attribute("TargetType"));
        var presenter = Assert.Single(template.Descendants(), element => element.Name.LocalName == "ContentPresenter");
        foreach (var property in new[] { "Content", "ContentTemplate", "ContentTemplateSelector", "ContentTransitions",
                     "Padding", "HorizontalContentAlignment", "VerticalContentAlignment" })
            Assert.Equal($"{{TemplateBinding {property}}}", (string?)presenter.Attribute(property));
        Assert.Equal("{ThemeResource DesktopSubtleButtonBackgroundBrush}", (string?)presenter.Attribute(XName.Get("DesktopButtonSurfaceMotion.Fill", "using:AniMeido.App.Controls")));
        Assert.Equal("{ThemeResource DesktopTextBrush}", (string?)presenter.Attribute("Foreground"));
        Assert.Null(presenter.Attribute("Width"));
        Assert.Null(presenter.Attribute("Height"));
        Assert.Contains(template.Descendants().Attributes(), attribute =>
            attribute.Name.LocalName == "Control.IsTemplateFocusTarget" && attribute.Value == "True");
        Assert.DoesNotContain(template.Descendants(), element => element.Name.LocalName == "Button");
    }

    [Fact]
    public void FilledChoiceHasNoUnderline()
    {
        Assert.DoesNotContain(ReadTemplate(Filled).Descendants(), element =>
            (string?)element.Attribute("VerticalAlignment") == "Bottom"
            && (string?)element.Attribute("Background") == "{ThemeResource DesktopAccentBrush}");
    }

    [Theory]
    [InlineData("Checked")]
    [InlineData("CheckedPointerOver")]
    [InlineData("CheckedPressed")]
    [InlineData("CheckedDisabled")]
    public void SelectedSectionUsesTheLightSelectionSurfaceAndKeepsMainText(string state)
    {
        var template = ReadTemplate(Filled);
        var presenter = Assert.Single(template.Descendants(), element => element.Name.LocalName == "ContentPresenter");
        var presenterName = Assert.IsType<string>((string?)presenter.Attribute(Xaml + "Name"));
        Assert.Contains(State(template, state).Descendants(), element => element.Name.LocalName == "Setter"
            && (string?)element.Attribute("Target") == presenterName + ".(controls:DesktopButtonSurfaceMotion.Fill)"
            && (string?)element.Attribute("Value") == "{ThemeResource DesktopSectionSelectedBrush}");
        Assert.DoesNotContain(State(template, state).Descendants(), element => element.Name.LocalName == "Setter"
            && ((string?)element.Attribute("Target"))?.EndsWith(".Foreground", StringComparison.Ordinal) == true
            && (string?)element.Attribute("Value") != "{ThemeResource DesktopTextBrush}");
    }

    [Fact]
    public void SelectionUsesAnAccentMarkerAtTheBottomInsteadOfAnAccentFilledSurface()
    {
        var template = ReadTemplate(Underlined);
        var marker = Assert.Single(template.Descendants(), element =>
            (string?)element.Attribute("Background") == "{ThemeResource DesktopAccentBrush}");
        Assert.Equal("Bottom", (string?)marker.Attribute("VerticalAlignment"));
        Assert.Equal("3", (string?)marker.Attribute("Height"));
        Assert.Equal("0", (string?)marker.Attribute("Opacity"));
        var markerName = Assert.IsType<string>((string?)marker.Attribute(Xaml + "Name"));
        foreach (var state in new[] { "Checked", "CheckedPointerOver", "CheckedPressed", "CheckedDisabled" })
            Assert.Contains(State(template, state).Descendants(), element => element.Name.LocalName == "Setter"
                && (string?)element.Attribute("Target") == markerName + ".Opacity"
                && (string?)element.Attribute("Value") == "1");
        Assert.DoesNotContain(template.Descendants().Where(element => element.Name.LocalName == "Setter"), setter =>
            (string?)setter.Attribute("Value") == "{ThemeResource DesktopAccentBrush}");
    }

    [Theory]
    [InlineData(Filled, "PointerOver", "DesktopButtonHoverBrush")]
    [InlineData(Filled, "Pressed", "DesktopButtonPressedBrush")]
    [InlineData(Underlined, "PointerOver", "DesktopButtonHoverBrush")]
    [InlineData(Underlined, "Pressed", "DesktopButtonPressedBrush")]
    [InlineData(Underlined, "CheckedPointerOver", "DesktopButtonHoverBrush")]
    [InlineData(Underlined, "CheckedPressed", "DesktopButtonPressedBrush")]
    public void PointerFeedbackUsesNeutralResources(string resource, string state, string brush)
    {
        var template = ReadTemplate(resource);
        var presenter = Assert.Single(template.Descendants(), element => element.Name.LocalName == "ContentPresenter");
        var target = (string?)presenter.Attribute(Xaml + "Name") + ".(controls:DesktopButtonSurfaceMotion.Fill)";
        Assert.Contains(State(template, state).Descendants(), element => element.Name.LocalName == "Setter"
            && (string?)element.Attribute("Target") == target
            && (string?)element.Attribute("Value") == $"{{ThemeResource {brush}}}");
    }

    private static XElement State(XElement template, string name)
        => Assert.Single(template.Descendants(), element => element.Name.LocalName == "VisualState"
            && (string?)element.Attribute(Xaml + "Name") == name);

    private static XElement ReadTemplate(string resource)
    {
        var path = Path.Combine(TestBuild.RepositoryRoot, "AniMeido.Desktop", "Themes", resource + ".xaml");
        var template = Assert.Single(XDocument.Load(path).Root!.Elements());
        Assert.Equal("ControlTemplate", template.Name.LocalName);
        var key = resource == Filled ? "DesktopFilledSectionTabTemplate" : "DesktopWindowsSectionTabTemplate";
        Assert.Equal(key, (string?)template.Attribute(Xaml + "Key"));
        return template;
    }
}
