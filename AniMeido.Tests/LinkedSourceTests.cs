using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace AniMeido.Tests;

[Trait("Category", "Mechanism")]
public sealed class LinkedSourceTests
{
    [Theory]
    [InlineData("Plugins/AniMeido.Plugin.Base.Core/AniMeido.Plugin.Base.Core.csproj")]
    [InlineData("AniMeido.Plugin.Base.Core.Tests/AniMeido.Plugin.Base.Core.Tests.csproj")]
    public void LinkedCoreSourcesHavePhysicalPathPlatformAnalysisRules(string projectPath)
    {
        var root = TestBuild.RepositoryRoot;
        var configuration = File.ReadAllText(Path.Combine(root, ".editorconfig"));
        var defaultSection = configuration.IndexOf("[*.cs]", StringComparison.Ordinal);
        Assert.True(defaultSection >= 0);

        var sources = LinkedSources(root, projectPath);
        Assert.NotEmpty(sources);
        // 测试支持目录整体接受平台分析；混合目录只要求真正链接进 Core 的文件。
        var sections = sources.Select(path => Path.GetDirectoryName(path) == "TestSupport" ? "TestSupport/*.cs" : path);
        Assert.All(sections.Distinct(), pattern =>
        {
            var section = Assert.Single(Regex.Matches(configuration,
                @"^\[" + Regex.Escape(pattern) + @"\][ \t]*\r?\n(?<settings>.*?)(?=^\[|\z)",
                RegexOptions.Multiline | RegexOptions.Singleline));
            Assert.True(section.Index > defaultSection);
            Assert.Matches(@"(?m)^[ \t]*dotnet_diagnostic\.CA1416\.severity[ \t]*=[ \t]*warning[ \t]*\r?$",
                section.Groups["settings"].Value);
        });
    }

    [Fact]
    public void SolutionProjectsDoNotLinkOtherTestSuitesOrShipTestSupport()
    {
        var root = TestBuild.RepositoryRoot;
        var projects = XDocument.Load(Path.Combine(root, "AniMeido.slnx"))
            .Descendants("Project").Attributes("Path").Select(path => path.Value).ToArray();
        Assert.NotEmpty(projects);
        Assert.All(projects, project =>
        {
            var sources = LinkedSources(root, project);
            Assert.DoesNotContain(sources, path => path.Contains(".Tests/", StringComparison.OrdinalIgnoreCase));
            if (!project.EndsWith(".Tests.csproj", StringComparison.OrdinalIgnoreCase))
                Assert.DoesNotContain(sources, path => path.StartsWith("TestSupport/", StringComparison.OrdinalIgnoreCase));
        });
    }

    private static string[] LinkedSources(string root, string projectPath)
    {
        var projectFile = Path.GetFullPath(projectPath, root);
        var directory = Path.GetDirectoryName(projectFile)!;
        return XDocument.Load(projectFile).Descendants("Compile").Attributes("Include")
            .SelectMany(include => include.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(source => Path.GetFullPath(source, directory))
            .Where(source => !source.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .Select(source => Path.GetRelativePath(root, source).Replace('\\', '/'))
            .ToArray();
    }
}
