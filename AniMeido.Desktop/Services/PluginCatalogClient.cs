using AniMeido.App.Models;
using AniMeido.Updates;

namespace AniMeido.App.Services;

public sealed record CatalogPluginRow(CatalogPlugin Plugin, string Action, bool CanInstall);

internal sealed class PluginCatalogClient(IHttpClientFactory clients, PluginPackageManager packages,
    IReadOnlyList<string> keys, Version appVersion)
{
    internal async Task<IReadOnlyList<CatalogPlugin>> ReadAsync(string channel, CancellationToken ct)
    {
        if (channel is not ("stable" or "preview")) throw new PluginOperationException("更新通道无效。");
        using var http = clients.CreateClient(InstalledUpdateService.HttpClientName);
        var url = $"https://dl.animeido.com/plugins/{channel}/catalog.json";
        using var catalog = await http.GetStreamAsync(url, ct).ConfigureAwait(false);
        using var sig = await http.GetStreamAsync(url + ".sig", ct).ConfigureAwait(false);
        return await PluginCatalogReader.ReadAsync(catalog, sig, keys, channel, ct).ConfigureAwait(false);
    }

    internal CatalogPluginRow Describe(CatalogPlugin plugin, IReadOnlyList<InstalledPluginInfo> installed)
    {
        if (string.Equals(plugin.Id, "AniMeido.Plugin.Player", StringComparison.OrdinalIgnoreCase))
            return new(plugin, "已停用", false);
        if (!plugin.Supports(appVersion)) return new(plugin, "与当前版本不兼容", false);
        var local = installed.FirstOrDefault(p => string.Equals(p.PluginId, plugin.Id, StringComparison.OrdinalIgnoreCase));
        if (local is null) return new(plugin, "安装", true);
        if (local.PendingUninstall) return new(plugin, "等待卸载", false);
        return Version.TryParse(local.CurrentVersion, out var version) && Version.Parse(plugin.Version) > version
            ? new(plugin, "更新", true) : new(plugin, "已安装", false);
    }

    internal async Task<PluginInstallResult> InstallAsync(CatalogPlugin plugin, CancellationToken ct)
    {
        if (!Describe(plugin, await packages.GetInstalledPluginsAsync(ct).ConfigureAwait(false)).CanInstall)
            throw new PluginOperationException("当前无法安装此版本的插件。");
        using var http = clients.CreateClient(InstalledUpdateService.HttpClientName);
        var dir = Directory.CreateTempSubdirectory("AniMeido-plugin-download-");
        try
        {
            var path = await UpdatePackageDownloader.DownloadAsync(plugin.Package, dir.FullName, http, cancellationToken: ct).ConfigureAwait(false);
            return await packages.InstallCatalogPackageAsync(path, plugin.Id, plugin.Version, ct).ConfigureAwait(false);
        }
        finally
        {
            try { dir.Delete(recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { Serilog.Log.Warning(ex, "无法清理插件下载临时目录"); }
        }
    }
}
