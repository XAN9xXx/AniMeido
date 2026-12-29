using AniMeido.App.Services;
using AniMeido.Contracts;
using Microsoft.UI.Xaml.Controls;
using Xunit;

namespace AniMeido.Desktop.Tests;

public static class DesktopTestTheme
{
    public static TheoryData<DesktopVisualStyle, bool> Modes => new()
    {
        { DesktopVisualStyle.Fluent10, false }, { DesktopVisualStyle.Fluent10, true },
        { DesktopVisualStyle.Fluent11, false }, { DesktopVisualStyle.Fluent11, true },
        { DesktopVisualStyle.Paper, false }, { DesktopVisualStyle.Paper, true },
    };

    internal static Task RunAsync(DesktopVisualStyle visual, bool dark, Func<Grid, Task> action,
        DesktopFontStyle font = DesktopFontStyle.System)
        => RunAsync(visual, dark, (root, _) => action(root), font);

    internal static async Task RunAsync(DesktopVisualStyle visual, bool dark, Func<Grid, ThemeService, Task> action,
        DesktopFontStyle font = DesktopFontStyle.System, Func<bool>? animations = null)
    {
        var directory = Directory.CreateTempSubdirectory("AniMeido-ui-");
        try
        {
            await UnoHeadlessTestHost.RunAsync(async root =>
            {
                var store = new DesktopSettingsStore(new TestPaths(directory.FullName));
                await store.SaveAsync(new DesktopSettings
                {
                    VisualStyle = visual.ToString(),
                    ThemeSetting = dark ? "Dark" : "Light",
                    FontStyle = font.ToString(),
                });
                await using var theme = animations is null ? new ThemeService(store) : new ThemeService(store, null, animations);
                await theme.InitializeThemeAsync(root);
                await action(root, theme);
            });
        }
        finally { directory.Delete(recursive: true); }
    }

    private sealed record TestPaths(string Directory) : IAppDataPaths
    {
        public string DatabasePath => Path.Combine(Directory, "test.db");
        public string BackupDirectory => Path.Combine(Directory, "Backups");
        public string LogDirectory => Path.Combine(Directory, "logs");
    }
}
