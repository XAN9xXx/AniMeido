namespace AniMeido.Plugin.Base.Services;

internal static class MetadataServiceSettings
{
    internal const string QueryBaseUrl = "https://api.animeido.com:38443";
    internal const string ImageBaseUrl = "https://img.animeido.com:38443";
    internal const string ClientName = "AniMeidoMetadata";

    internal static Uri QueryEndpoint(bool isolated, string? localPort)
    {
        if (!isolated || string.IsNullOrEmpty(localPort)) return new Uri(QueryBaseUrl);
        if (!ushort.TryParse(localPort, out var port) || port == 0)
            throw new InvalidOperationException("ANIMEIDO_LOCAL_METADATA_PORT 需要使用 1 至 65535 的本机端口。");
        return new Uri($"http://127.0.0.1:{port}");
    }

    internal static void ConfigureClient(HttpClient client)
    {
        client.BaseAddress = QueryEndpoint(AppDataRoots.IsIsolated, Environment.GetEnvironmentVariable("ANIMEIDO_LOCAL_METADATA_PORT"));
        client.Timeout = TimeSpan.FromSeconds(10);
        var version = typeof(MetadataDataSource).Assembly.GetName().Version?.ToString(3);
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent", $"XAN9xXx/AniMeido/{version} (https://github.com/XAN9xXx/AniMeido)");
    }
}
