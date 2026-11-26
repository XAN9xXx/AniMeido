using System.Xml.Linq;
using Xunit;

namespace AniMeido.Plugin.Bangumi;

public class WorkspaceTests
{
    private static XElement Element(string name)
    {
        var dir=new DirectoryInfo(AppContext.BaseDirectory);
        while(dir!=null && !File.Exists(Path.Combine(dir.FullName,"AniMeido.slnx")))dir=dir.Parent;
        var tree=XDocument.Load(Path.Combine(dir!.FullName,"Plugins","AniMeido.Plugin.Bangumi","AccountPane.xaml"));
        return Assert.Single(tree.Descendants(),e=>(string?)e.Attribute(XName.Get("Name","http://schemas.microsoft.com/winfx/2006/xaml"))==name);
    }

    [Theory]
    [InlineData("AccountTab","AccountClick")]
    [InlineData("BrowseAction","BrowseClick")]
    [InlineData("TransferAction","TransferHubClick")]
    public void EachDestinationIsAVisibleKeyboardControl(string name,string action)
    {
        var control=Element(name);
        Assert.Equal("ToggleButton",control.Name.LocalName);
        Assert.Equal(action,(string?)control.Attribute("Click"));
        Assert.NotNull(control.Attribute("Content"));
    }

    [Fact]
    public void PosterAndTitleOpenOneEditorAndPageActionsAreOutsideScroll()
    {
        var poster=Assert.Single(Element("ShelfItems").Descendants(),e=>e.Name.LocalName=="Button");
        Assert.Equal("EditClick",(string?)poster.Attribute("Click"));
        Assert.NotNull(poster.Attribute("AutomationProperties.Name"));
        Assert.Contains(poster.Descendants(),e=>e.Name.LocalName=="Image");
        Assert.DoesNotContain(Element("StepPrimary").Ancestors(),e=>e.Name.LocalName=="ScrollViewer");
    }
}
