using AniMeido.App.Services;
using Microsoft.Win32;

namespace AniMeido.Tests;

internal static class InstallationFixture
{
    internal static InstalledAppContext CreateContext(MockAppDataPaths paths, bool installed)
    {
        var root = Path.Combine(paths.RootDirectory, "install");
        var directory = Path.Combine(root, installed ? "app-3.0.0" : "debug");
        Directory.CreateDirectory(directory);
        // Fake state and exe live exclusively in fixture-owned TEMP. Never execute the exe.
        File.WriteAllText(Path.Combine(root, "state.json"),
            """{"schema":1,"current":"3.0.0","currentHealthy":false,"failedStarts":0,"failedVersions":[]}""");
        var executable = Path.Combine(directory, "AniMeido.App.exe");
        File.WriteAllText(executable, "test-only, never executed");
        return new InstalledAppContext(executable);
    }
}

internal sealed class FakeInstallationRegistry : IInstallationRegistry
{
    internal Dictionary<RegistryHive, UninstallEntry> Entries { get; } = [];
    internal List<RegistryHive> Reads { get; } = [];
    internal RegistryHive? FailureHive { get; init; }
    internal string? WrittenVersion { get; private set; }
    internal bool KeyExists { get; init; } = true;
    internal bool FailWrite { get; init; }

    public UninstallEntry? ReadLegacyInstallation(RegistryHive hive)
    {
        Reads.Add(hive);
        if (hive == FailureHive)
            throw new UnauthorizedAccessException("test-only read failure");
        return Entries.GetValueOrDefault(hive);
    }

    public void UpdateDisplayVersionIfPresent(string version)
    {
        if (FailWrite)
            throw new UnauthorizedAccessException("test-only write failure");
        if (KeyExists)
            WrittenVersion = version;
    }
}
