using System.Net;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;

namespace AniMeido.BangumiRelay;

internal static class Relay
{
    private const string Callback = "https://auth.animeido.com/bangumi/callback";
    internal static WebApplication Build(string id, string workerKey, HttpClient upstream, int port)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        // ASP.NET 默认请求日志会带上回调查询串。不要把授权码或票据写入日志。
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 8192;
            k.Limits.MaxRequestLineSize = 8192;
            k.Limits.MaxConcurrentConnections = 128;
            k.Listen(IPAddress.Loopback, port);
        });
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = 429;
            options.AddTokenBucketLimiter("requests", o =>
            {
                o.TokenLimit = 120; o.TokensPerPeriod = 30;
                o.ReplenishmentPeriod = TimeSpan.FromSeconds(10); o.QueueLimit = 0;
            });
        });
        var app = builder.Build();
        var sessions = new Sessions(() => DateTimeOffset.UtcNow);
        app.Use(async (ctx,next) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
            try { await next(); }
            catch (BadHttpRequestException e) { ctx.Response.StatusCode = e.StatusCode; }
            catch (Exception e) when (e is ArgumentException or JsonException or FormatException)
            { ctx.Response.StatusCode = 400; }
        });
        app.UseRateLimiter();
        var routes = app.MapGroup("/bangumi").RequireRateLimiting("requests");
        routes.MapGet("/callback", (HttpContext ctx) =>
        {
            var q = ctx.Request.Query;
            if (q.Count > 8 || q.Any(k => k.Value.Count != 1) || !q.ContainsKey("state")) return Results.BadRequest();
            var code = q["code"].ToString();
            var denied = q.ContainsKey("error");
            if (!denied && string.IsNullOrWhiteSpace(code)) return Results.BadRequest();
            ctx.Response.Headers.Location = sessions.Callback(q["state"].ToString(), denied ? null : code);
            return Results.StatusCode(303);
        });

        foreach (var action in new[] { "start", "redeem", "refresh" })
        {
            routes.MapPost("/" + action, async (HttpContext ctx) =>
            {
                if (!ctx.Request.HasJsonContentType() || ctx.Request.Headers.ContainsKey("Origin"))
                    return Results.StatusCode(415);
                using var doc = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted);
                var data = doc.RootElement;
                if (data.ValueKind != JsonValueKind.Object) return Results.BadRequest();
                if (action == "start")
                {
                    if (!data.TryGetProperty("port", out var p) || p.ValueKind != JsonValueKind.Number ||
                        !p.TryGetInt32(out var localPort)) return Results.BadRequest();
                    string state;
                    try { state = sessions.Begin(localPort, Text(data, "challenge")); }
                    catch (SessionLimitException) { return Results.StatusCode(429); }
                    var authorize = QueryHelpers.AddQueryString("https://bgm.tv/oauth/authorize",
                        new Dictionary<string,string?> { ["client_id"]=id, ["redirect_uri"]=Callback,
                            ["response_type"]="code", ["state"]=state });
                    return Results.Json(new { state, authorize });
                }
                var fields = new Dictionary<string,string>();
                if (action == "redeem")
                {
                    var state = Text(data,"state");
                    fields["code"] = sessions.Take(state,Text(data,"ticket"),Text(data,"proof"));
                    fields["grant_type"] = "authorization_code";
                    fields["state"] = state;
                }
                else
                {
                    fields["grant_type"] = "refresh_token";
                    fields["refresh_token"] = Text(data,"refresh_token");
                }
                return await Exchange(upstream, workerKey, fields, ctx.RequestAborted);
            });
        }
        return app;
    }

    private static string Text(JsonElement data, string name) =>
        data.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String &&
            field.GetString() is { Length: > 0 } s ? s : throw new ArgumentException();

    private static async Task<IResult> Exchange(HttpClient http, string workerKey, Dictionary<string,string> fields, CancellationToken ct)
    {
        try
        {
            using var form = new FormUrlEncodedContent(fields);
            using var req = new HttpRequestMessage(HttpMethod.Post,"https://auth.animeido.com/_egress/bangumi/token") { Content = form };
            req.Headers.Authorization = new("Bearer",workerKey);
            req.Headers.Accept.ParseAdd("application/json");
            using var res = await http.SendAsync(req, ct);
            using var doc = JsonDocument.Parse(await res.Content.ReadAsByteArrayAsync(ct));
            var body = doc.RootElement;
            if (body.ValueKind != JsonValueKind.Object) return Results.StatusCode(502);
            if (!res.IsSuccessStatusCode)
            {
                var error = body.TryGetProperty("error",out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
                error = error is "invalid_client" or "invalid_grant" or "invalid_request" or "unauthorized_client"
                    or "redirect_uri_mismatch" or "invalid_scope" or "access_denied" ? error : "provider_rejected";
                return Results.Json(new { error }, statusCode: error == "invalid_grant" ? 400 : 502);
            }
            if (!body.TryGetProperty("expires_in", out var expiry) || expiry.ValueKind != JsonValueKind.Number ||
                !expiry.TryGetInt32(out var expires_in) || expires_in <= 0) return Results.StatusCode(502);
            return Results.Json(new { access_token=Text(body,"access_token"), refresh_token=Text(body,"refresh_token"), expires_in });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Results.StatusCode(502); }
        catch (Exception e) when (e is HttpRequestException or JsonException or IOException or ArgumentException)
        { return Results.StatusCode(502); }
    }
}
