using Microsoft.UI.Xaml;
using AniMeido.Contracts;

namespace AniMeido.Mobile;

public sealed partial class App : Application
{
    private Window? _window;
    public App() => InitializeComponent();

    internal void OnForeground()
    {
        if (_window is {} window)
            window.DispatcherQueue.TryEnqueue(() => (window.Content as MobileShell)?.OnForeground());
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window ??= new Window { Content = new MobileShell() };
        _window.Activate();
    }
}

internal sealed class MobilePaths(string files) : IAppDataPaths
{
    public string DatabasePath => Path.Combine(files, "animeido.db");
    public string BackupDirectory => Path.Combine(files, "backups");
    public string LogDirectory => Path.Combine(files, "logs");
}
