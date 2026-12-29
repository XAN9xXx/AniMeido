using System.Reflection;

namespace AniMeido.Tests;

internal static partial class TestBuild
{
    internal static Assembly LoadAssembly(string assemblyName)
        => Assembly.LoadFrom(Output(assemblyName));

    internal static string Output(string assemblyName)
    {
        var metadata = typeof(TestBuild).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>();
        var path = Assert.Single(metadata, item => item.Key == "TestBuildOutput." + assemblyName).Value;
        Assert.NotNull(path);
        Assert.True(File.Exists(path), $"本次构建产物不存在：{path}");
        return path;
    }
}
