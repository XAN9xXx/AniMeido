using System.Text.Json;

namespace AniMeido.Updates;

public sealed record CatalogPlugin(string Id, string Name, string Description, string Version,
    Version MinAppVersion, Version? MaxAppVersion, UpdatePackage Package)
{
    public bool Supports(Version app) => app >= MinAppVersion && (MaxAppVersion is null || app <= MaxAppVersion);
}

internal sealed record CatalogDocument(int Schema, string? Channel, CatalogEntry?[]? Plugins);
internal sealed record CatalogEntry(string? Id, string? Name, string? Description, string? Version,
    string? MinAppVersion, string? MaxAppVersion, PackageDocument? Package);

public static class PluginCatalogReader
{
    public static async Task<IReadOnlyList<CatalogPlugin>> ReadAsync(Stream catalog, Stream signature,
        IEnumerable<string> keys, string channel, CancellationToken ct)
    {
        var bytes = await UpdateManifestReader.ReadLimitedAsync(catalog, UpdateManifestReader.MaxManifestBytes, UpdateErrorKind.ManifestTooLarge, ct).ConfigureAwait(false);
        var sig = await UpdateManifestReader.ReadLimitedAsync(signature, UpdateManifestReader.MaxSignatureBytes, UpdateErrorKind.SignatureTooLarge, ct).ConfigureAwait(false);
        UpdateSignature.Verify(bytes, sig, keys);
        try
        {
            var doc = JsonSerializer.Deserialize(bytes, ManifestJsonContext.Default.CatalogDocument);
            if (doc is not { Schema: 1, Plugins: { Length: <= 256 } } || channel is not ("stable" or "preview") || doc.Channel != channel) throw Invalid();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<CatalogPlugin>();
            foreach (var item in doc.Plugins)
            {
                if (item?.Id is not { Length: >= 3 and <= 128 } id || !char.IsAsciiLetterOrDigit(id[0])
                    || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') || !ids.Add(id)
                    || string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 128 || item.Description?.Length > 2048
                    || !Version.TryParse(item.Version, out _) || !Version.TryParse(item.MinAppVersion, out var min)
                    || item.Package is not { Urls.Length: >= 1 and <= 8, Size: > 0 and <= 536870912, Sha256.Length: 64 } pack
                    || !pack.Sha256.All(char.IsAsciiHexDigit)) throw Invalid();
                Version? max = null;
                if (item.MaxAppVersion is not null && (!Version.TryParse(item.MaxAppVersion, out max) || max < min)) throw Invalid();
                var urls = pack.Urls.Select(s => Uri.TryCreate(s, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
                    && uri.Host.Length != 0 && uri.UserInfo.Length == 0 ? uri : throw Invalid()).ToArray();
                result.Add(new(id, item.Name, item.Description ?? "", item.Version!, min, max,
                    new UpdatePackage(urls, pack.Size, pack.Sha256.ToLowerInvariant())));
            }
            return result;
        }
        catch (JsonException ex) { throw new UpdateException(UpdateErrorKind.InvalidManifest, "插件目录格式无效。", ex); }
    }

    private static UpdateException Invalid() => new(UpdateErrorKind.InvalidManifest, "插件目录字段无效或通道不匹配。");
}
