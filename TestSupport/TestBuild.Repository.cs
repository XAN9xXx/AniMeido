namespace AniMeido.Tests;

internal static partial class TestBuild
{
    internal static string RepositoryRoot { get; } = FindRepository();

    internal static string ReadSource(string path)
        => File.ReadAllText(Path.Combine(RepositoryRoot, path));

    private static string FindRepository()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "AniMeido.slnx")))
                return directory.FullName;
        }
        throw new DirectoryNotFoundException($"从 {AppContext.BaseDirectory} 向上找不到 AniMeido.slnx。");
    }
}
