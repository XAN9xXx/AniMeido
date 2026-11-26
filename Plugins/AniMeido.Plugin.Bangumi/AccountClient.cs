using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AniMeido.Plugin.Bangumi;

internal sealed record Tokens(string Access, string Refresh, DateTimeOffset Expires)
{
    public override string ToString() => "[Bangumi credentials]";
}
internal sealed class RelayAuthorizationException(string message) : Exception(message);
internal sealed record Profile(string Name, string Username, Uri? Avatar) { internal long AccountId {get;init;} }

internal sealed partial class AccountClient(HttpClient http, Uri relay)
{
    internal AccountClient(HttpClient http) : this(http, new Uri("https://auth.animeido.com/")) { }

    internal static string Challenge(string proof) =>
        Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(proof)));
    private static string Base64Url(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+','-').Replace('/','_');

    public async Task<Tokens> ConnectAsync(Action<Uri> openBrowser, CancellationToken ct)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lifetime.CancelAfter(TimeSpan.FromMinutes(5));
        var token = lifetime.Token;
        using var listener = new TcpListener(IPAddress.Loopback,0);
        listener.Start(4);
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var proof = Base64Url(RandomNumberGenerator.GetBytes(32));
        using var start = await PostAsync("start", new { port, challenge=Challenge(proof) }, token);
        var state = Required(start.RootElement, "state");
        var uri = new Uri(Required(start.RootElement,"authorize"));
        if (uri.Scheme != "https" || uri.Host != "bgm.tv" || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
            uri.AbsolutePath != "/oauth/authorize" || uri.Fragment.Length != 0)
            throw new InvalidDataException("授权页地址无效。");
        openBrowser(uri);
        while (true)
        {
            using var socket = await listener.AcceptTcpClientAsync(token);
            socket.NoDelay = true;
            using var stream = socket.GetStream();
            using var read = CancellationTokenSource.CreateLinkedTokenSource(token);
            read.CancelAfter(TimeSpan.FromSeconds(3));
            string? path;
            try { path = await ReadRequestAsync(stream, port, read.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { continue; }
            catch (IOException) { continue; }
            if (path == null || !Uri.TryCreate($"http://127.0.0.1:{port}"+path,UriKind.Absolute,out var callback)
                || callback.AbsolutePath != "/bangumi") continue;
            var query = System.Web.HttpUtility.ParseQueryString(callback.Query);
            if (query["state"] != state) continue;
            bool denied = query["error"] != null;
            var ticket = query["ticket"];
            if (!denied && string.IsNullOrEmpty(ticket)) continue;
            byte[] body = Encoding.UTF8.GetBytes(denied ? "授权已取消，可以关闭此页。" : "已返回 AniMeido，可以关闭此页。");
            try
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\nContent-Length: "+body.Length+"\r\n\r\n"), token);
                await stream.WriteAsync(body,token);
            }
            catch (IOException) { /* 浏览器已关闭，仍可完成这次有效的交接。 */ }
            if (denied) throw new RelayAuthorizationException("你取消了 Bangumi 授权。");
            return await TokenRequestAsync("redeem", new {state,ticket,proof},token);
        }
    }

    private static async Task<string?> ReadRequestAsync(NetworkStream stream, int port, CancellationToken ct)
    {
        var bytes = new byte[8192];
        int used = 0;
        while (used < bytes.Length)
        {
            var n = await stream.ReadAsync(bytes.AsMemory(used),ct);
            if(n == 0) break;
            used += n;
            if (bytes.AsSpan(0,used).IndexOf("\r\n\r\n"u8) < 0) continue;
            var lines=Encoding.ASCII.GetString(bytes,0,used).Split("\r\n");
            var first=lines[0].Split(' ');
            return first is ["GET", var path, "HTTP/1.1"] && path.StartsWith("/bangumi?",StringComparison.Ordinal)
                && lines.Contains($"Host: 127.0.0.1:{port}",StringComparer.OrdinalIgnoreCase) ? path : null;
        }
        return null;
    }

    public Task<Tokens> RefreshAsync(Tokens tokens,CancellationToken ct) =>
        TokenRequestAsync("refresh", new {refresh_token=tokens.Refresh},ct);

    internal async Task VerifyOwnerAsync(Tokens tokens,long expected,CancellationToken ct)
    {
        if(expected<=0 || (await IdentityAsync(tokens,ct)).AccountId!=expected)
            throw new InvalidDataException("账号已变化，请重新打开外站账号。");
    }

    public async Task<Profile> IdentityAsync(Tokens tokens,CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.bgm.tv/v0/me");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer",tokens.Access);
        using var res = await http.SendAsync(req,ct);
        res.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await res.Content.ReadAsByteArrayAsync(ct));
        var row = doc.RootElement;
        var user=Required(row,"username");
        var name=row.TryGetProperty("nickname", out var nick) ? nick.GetString() : null;
        Uri? image=null;
        if (row.TryGetProperty("avatar",out var av) && av.ValueKind == JsonValueKind.Object
            && av.TryGetProperty("medium",out var m) && Uri.TryCreate(m.GetString(),UriKind.Absolute,out var url)
            && url.Scheme=="https" && url.IsDefaultPort && url.UserInfo.Length==0 && url.Host=="lain.bgm.tv") image=url;
        return new(string.IsNullOrWhiteSpace(name) ? user : name,user,image){AccountId=row.TryGetProperty("id",out var id) && id.TryGetInt64(out var number)?number:0};
    }

    private async Task<Tokens> TokenRequestAsync(string path, object body,CancellationToken ct)
    {
        using var doc=await PostAsync(path,body,ct);
        var data=doc.RootElement;
        var seconds=data.GetProperty("expires_in").GetInt32();
        if (seconds <= 0) throw new InvalidDataException("授权结果无效。");
        return new(Required(data,"access_token"),Required(data,"refresh_token"),DateTimeOffset.UtcNow.AddSeconds(seconds));
    }

    private async Task<JsonDocument> PostAsync(string path,object body,CancellationToken ct)
    {
        using var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body, JsonSerializerOptions.Web));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var res = await http.PostAsync(new Uri(relay, "/bangumi/" + path), content, ct);
        if (!res.IsSuccessStatusCode && path is ("redeem" or "refresh"))
        {
            string? reason = null;
            try
            {
                using var error = JsonDocument.Parse(await res.Content.ReadAsByteArrayAsync(ct));
                if (error.RootElement.ValueKind == JsonValueKind.Object && error.RootElement.TryGetProperty("error", out var field)
                    && field.ValueKind == JsonValueKind.String) reason = field.GetString();
            }
            catch (JsonException) { /* 中转或网络代理可能未返回 JSON。 */ }
            throw new RelayAuthorizationException(reason switch
            {
                "invalid_client" => "Bangumi 未接受应用凭据，请联系维护者。",
                "redirect_uri_mismatch" => "授权回调地址不一致，请联系维护者。",
                "invalid_grant" => path == "refresh" ? "未能续期，请重新连接 Bangumi。" : "Bangumi 未接受本次授权码。请重新连接；如再次出现，请联系维护者。",
                "invalid_scope" or "unauthorized_client" => "Bangumi 不允许当前应用使用此次授权，请检查应用设置。",
                "access_denied" => "Bangumi 拒绝了此次授权。",
                _ => (path == "refresh" ? "刷新授权" : "将授权码换为登录凭据") + $"失败（中转 HTTP {(int)res.StatusCode}）。请稍后重试。"
            });
        }
        res.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await res.Content.ReadAsByteArrayAsync(ct));
    }

    private static string Required(JsonElement obj,string name) =>
        obj.GetProperty(name).GetString() is { Length: >0 } s ? s : throw new InvalidDataException("授权结果无效。");
}
