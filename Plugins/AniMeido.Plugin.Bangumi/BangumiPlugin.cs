using AniMeido.Contracts;
using AniMeido.Contracts.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;

namespace AniMeido.Plugin.Bangumi;

public sealed class BangumiPlugin : IPlugin
{
    public string PluginID => "AniMeido.Plugin.Bangumi";
    public string DisplayName => "Bangumi 账户";
    public string Version => "0.3.0";
    public bool IsRequired => false;
    public IEnumerable<PluginNavigationItem> GetNavigationItems() => [];
    public Task InitializeAsync(IServiceCollection services)
    {
        services.AddSingleton<AccountWindowLauncher>();
        services.AddSingleton<IPluginCommandLauncher>(s => s.GetRequiredService<AccountWindowLauncher>());
        services.AddSingleton<IPluginSettingsLauncher>(s => s.GetRequiredService<AccountWindowLauncher>());
        return Task.CompletedTask;
    }
}

internal sealed class AccountWindowLauncher(AniMeido.Contracts.PersonalAnime.IPersonalAnimeDataGateway personalData) : IPluginCommandLauncher, IPluginSettingsLauncher
{
    private Window? _window;
    public Task InvokeCommandAsync(string commandId,CancellationToken cancellationToken=default)
        => commandId == "AniMeido.Plugin.Bangumi.open" ? Open(cancellationToken) : throw new ArgumentException(nameof(commandId));
    public Task OpenSettingsAsync(string settingsId,CancellationToken cancellationToken=default)
        => settingsId == "AniMeido.Plugin.Bangumi.settings" ? Open(cancellationToken) : throw new ArgumentException(nameof(settingsId));

    private Task Open(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_window is null)
        {
            var content=new AccountPane { PersonalData=personalData };
            var window=new Window { Title="外站账号",Content=content };
            _window=window;
            content.Loaded+=SizeOnFirstLoad;
            void SizeOnFirstLoad(object sender, RoutedEventArgs args)
            {
                content.Loaded-=SizeOnFirstLoad;
                var scale=content.XamlRoot?.RasterizationScale ?? 1;
                window.AppWindow.Resize(new Windows.Graphics.SizeInt32(
                    (int)Math.Round(720*scale), (int)Math.Round(640*scale)));
            }
            _window.Closed+=(_,_)=>{content.Stop();_window=null;};
        }
        _window.Activate();
        return Task.CompletedTask;
    }
}
