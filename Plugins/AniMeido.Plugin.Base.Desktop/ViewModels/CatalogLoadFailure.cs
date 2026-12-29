using AniMeido.Plugin.Base.Exceptions;
using System.Text.Json;

namespace AniMeido.Plugin.Base.ViewModels;

internal static class CatalogLoadFailure
{
    internal static bool IsDataFailure(Exception error)
        => error is HttpRequestException or MetadataServiceException or InvalidOperationException or JsonException;

    internal static bool CanPresent(Exception error)
        => IsDataFailure(error) || error is TaskCanceledException;

    internal static string MessageFor(Exception error) => error switch
    {
        HttpRequestException => $"网络请求失败：{error.Message}",
        MetadataServiceException { IsRateLimited: true } => MetadataServiceException.RateLimitMessage,
        MetadataServiceException => $"数据源请求失败：{error.Message}",
        TaskCanceledException => "网络请求超时，请检查网络后重试",
        _ => $"数据解析失败：{error.Message}",
    };
}
