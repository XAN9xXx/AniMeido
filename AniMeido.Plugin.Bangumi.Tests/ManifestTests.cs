using System.Text.Json;
using Xunit;

namespace AniMeido.Plugin.Bangumi;

public sealed class ManifestTests
{
    [Fact]
    public void ExternalAccountEntryIsOnDemandAndDeclaresOnlyApprovedDataGateway()
    {
        using var doc=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"plugin.manifest.json")));
        var m=doc.RootElement;
        Assert.Equal("0.2.0",m.GetProperty("version").GetString());
        Assert.Equal("3.0.1",m.GetProperty("minAppVersion").GetString());
        var c=m.GetProperty("contributes");
        var entry=Assert.Single(c.GetProperty("commands").EnumerateArray());
        Assert.Equal("外站账号",entry.GetProperty("title").GetString());
        var id=entry.GetProperty("id").GetString();
        Assert.Equal(id,Assert.Single(c.GetProperty("navigation").EnumerateArray()).GetProperty("command").GetString());
        Assert.Contains("onCommand:"+id,m.GetProperty("activationEvents").EnumerateArray().Select(x=>x.GetString()));
        Assert.DoesNotContain("onStartupFinished",m.GetProperty("activationEvents").EnumerateArray().Select(x=>x.GetString()));
        Assert.Equal("personalAnimeData",Assert.Single(c.GetProperty("capabilities").EnumerateArray()).GetString());
    }
}
