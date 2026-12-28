using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace AniMeido.Plugin.Base.Services;

internal static class FeedbackInbox
{
    internal static Uri Endpoint(bool isolated) => new(isolated ? "http://127.0.0.1:18764" : "https://feedback.animeido.com");

    // 所有反馈页面共用连接池，收件箱随本次进程的数据目录确定。
    internal static readonly HttpClient SharedClient = new(new HttpClientHandler
        { UseProxy = !AppDataRoots.IsIsolated, AllowAutoRedirect = false, UseCookies = false })
        { BaseAddress = Endpoint(AppDataRoots.IsIsolated), Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 4096 };

    internal static async Task<string> SubmitAsync(HttpClient client, FeedbackSubmission draft)
    {
        using var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(draft, JsonSerializerOptions.Web));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var response = await client.PostAsync("/v1/feedback", content);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new InvalidDataException("提交较频繁，请一分钟后重试。");
        if (!response.IsSuccessStatusCode) throw new HttpRequestException("接收失败。", null, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
        if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("receipt", out var field)
            && field.ValueKind == JsonValueKind.String && field.GetString() is { Length: 35 } receipt
            && receipt.StartsWith("FB-", StringComparison.Ordinal) && Guid.TryParseExact(receipt.AsSpan(3), "N", out _))
            return receipt;
        throw new InvalidDataException("尚未取得有效反馈编号，请重试。");
    }
}
