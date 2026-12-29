using System.Reflection;

namespace AniMeido.Tests;

internal static class TestBuild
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

    internal static string RepositoryRoot
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AniMeido.slnx")))
                directory = directory.Parent;
            Assert.NotNull(directory);
            return directory.FullName;
        }
    }
}
