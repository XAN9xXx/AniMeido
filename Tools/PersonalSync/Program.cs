using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.Sqlite;

const int maxSpaces = 1024;
const int maxActiveInvites = 8;
const int maxDevicesPerSpace = 16;

var builder = WebApplication.CreateBuilder(args);
string path = builder.Configuration["db"] ?? throw new ArgumentException("指定独立收件库：--db <absolute path>");
if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("请使用绝对路径");
var connectionString = new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true }.ToString();
builder.WebHost.ConfigureKestrel(o =>
{
    o.Listen(IPAddress.Loopback, builder.Configuration.GetValue("port", 18768));
    o.Limits.MaxRequestBodySize = 1024 * 1024;
});
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow);
// 代理另做按 IP 限流。全局预算不取决于客户端提供的地址，约束六位码同时暴露的数量和猜测次数。
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddFixedWindowLimiter("spaces", limit =>
    {
        limit.PermitLimit = 30;
        limit.Window = TimeSpan.FromMinutes(1);
    });
    options.AddFixedWindowLimiter("pair", limit =>
    {
        limit.PermitLimit = 10;
        limit.Window = TimeSpan.FromMinutes(1);
    });
});
var app = builder.Build();
using (var store = Open())
{
    using var init = store.CreateCommand();
    init.CommandText = """
        PRAGMA journal_mode=WAL;
        CREATE TABLE IF NOT EXISTS spaces(id INTEGER PRIMARY KEY, publicId TEXT NOT NULL UNIQUE, revision INTEGER NOT NULL DEFAULT 0, works TEXT NOT NULL DEFAULT '{}');
        CREATE TABLE IF NOT EXISTS space_profiles(space INTEGER PRIMARY KEY REFERENCES spaces(id) ON DELETE CASCADE, profile TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS devices(key TEXT PRIMARY KEY, space INTEGER NOT NULL REFERENCES spaces(id));
        CREATE INDEX IF NOT EXISTS ix_devices_space ON devices(space);
        CREATE TABLE IF NOT EXISTS device_info(id TEXT PRIMARY KEY, key TEXT NOT NULL UNIQUE REFERENCES devices(key) ON DELETE CASCADE, name TEXT NOT NULL);
        INSERT INTO device_info SELECT lower(hex(randomblob(16))), key, '已配对设备' FROM devices WHERE key NOT IN (SELECT key FROM device_info);
        DROP TABLE IF EXISTS recovery_codes;
        CREATE TABLE IF NOT EXISTS invites(code TEXT PRIMARY KEY, issuer TEXT NOT NULL REFERENCES devices(key) ON DELETE CASCADE UNIQUE, expires INTEGER NOT NULL);
        """;
    init.ExecuteNonQuery();
}
app.Use(async (context, next) =>
{
    if (context.Request.Headers.ContainsKey("Origin") || context.Request.Host.Host != "127.0.0.1")
    { context.Response.StatusCode = 403; return; }
    context.Response.Headers.CacheControl = "no-store";
    await next();
});
app.UseRateLimiter();
app.MapPost("/spaces", (Register registration) => InTransaction((db, tx) =>
{
    if (Convert.ToInt64(Query(db, tx, "SELECT count(*) FROM spaces")) >= maxSpaces)
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    long space = Convert.ToInt64(Query(db, tx, "INSERT INTO spaces(publicId) VALUES ($a) RETURNING id", Guid.NewGuid().ToString("N")));
    return Device(db, tx, space, registration.Name);
})).RequireRateLimiting("spaces");
app.MapPost("/invites", (HttpContext ctx) => Authorized(ctx, (db, tx, space, key) =>
{
    if (Full(db, tx, space)) return Results.Conflict();
    Query(db, tx, "DELETE FROM invites WHERE expires <= unixepoch()");
    if (Convert.ToInt64(Query(db, tx, "SELECT count(*) FROM invites WHERE issuer<>$a", key)) >= maxActiveInvites)
        return Results.StatusCode(StatusCodes.Status429TooManyRequests);
    for (int attempt = 0; attempt < 16; attempt++)
    {
        string code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        // A collision must not replace another invitation or reissue our own active code.
        if (Query(db, tx, "SELECT 1 FROM invites WHERE code=$a", code) != null) continue;
        Query(db, tx, "DELETE FROM invites WHERE issuer=$a", key);
        Query(db, tx, "INSERT INTO invites VALUES ($a,$b,unixepoch()+300)", code, key);
        return Results.Ok(new { code });
    }
    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
}));
app.MapPost("/join", (Invitation invitation) => InTransaction((db, tx) =>
{
    if (invitation.Code is not { Length: 6 } || !invitation.Code.All(char.IsAsciiDigit)) return Results.BadRequest();
    object? space = Query(db, tx, "SELECT d.space FROM invites i JOIN devices d ON d.key=i.issuer WHERE code=$a AND expires>unixepoch()", invitation.Code);
    if (space is not long id) return Results.NotFound();
    if (Full(db, tx, id)) return Results.Conflict();
    Query(db, tx, "DELETE FROM invites WHERE code=$a", invitation.Code);
    return Device(db, tx, id, invitation.Name);
})).RequireRateLimiting("pair");
app.MapGet("/devices", (HttpContext ctx) => Authorized(ctx, (db, tx, space, key) =>
{
    using var cmd = db.CreateCommand();
    cmd.Transaction = tx;
    cmd.CommandText = "SELECT i.id, i.name, d.key=$key FROM device_info i JOIN devices d USING(key) WHERE d.space=$space ORDER BY 3 DESC, i.name, i.id";
    cmd.Parameters.AddWithValue("$key", key);
    cmd.Parameters.AddWithValue("$space", space);
    using var reader = cmd.ExecuteReader();
    List<object> devices = [];
    while (reader.Read()) devices.Add(new { id = reader.GetString(0), name = reader.GetString(1), current = reader.GetBoolean(2) });
    return Results.Ok(devices);
}, readOnly: true));
app.MapPost("/devices/revoke", (HttpContext ctx, Revoke target) => Authorized(ctx, (db, tx, space, key) =>
{
    if (!Guid.TryParseExact(target.Id, "N", out _)) return Results.BadRequest();
    var found = Query(db, tx, "DELETE FROM devices WHERE space=$a AND key<>$b AND key=(SELECT key FROM device_info WHERE id=$c) RETURNING 1", space, key, target.Id);
    return found is null ? Results.NotFound() : Results.Ok();
}));
app.MapPost("/disconnect", (HttpContext ctx) => Authorized(ctx, (db, tx, space, key) =>
{
    Query(db, tx, "DELETE FROM devices WHERE key=$a", key);
    Query(db, tx, "DELETE FROM spaces WHERE id=$a AND NOT EXISTS(SELECT 1 FROM devices WHERE space=$a)", space);
    return Results.Ok();
}));
app.MapGet("/state", (HttpContext ctx) => Authorized(ctx, (db, tx, space, _) =>
{
    long revision = Convert.ToInt64(Query(db, tx, "SELECT revision FROM spaces WHERE id=$a", space));
    string id = (string)Query(db, tx, "SELECT publicId FROM spaces WHERE id=$a", space)!;
    var works = JsonSerializer.Deserialize<JsonElement>((string)Query(db, tx, "SELECT works FROM spaces WHERE id=$a", space)!);
    if (!ctx.Request.Query.TryGetValue("protocol", out var protocol))
        return Results.Ok(new { space = id, revision, works });
    if (protocol != "2") return Results.BadRequest();
    string json = (string?)Query(db, tx, "SELECT profile FROM space_profiles WHERE space=$a", space) ?? SharedProfile.Empty;
    return Results.Ok(new { space = id, revision, works, protocol = 2, profile = JsonSerializer.Deserialize<JsonElement>(json) });
}, readOnly: true));
app.MapPost("/state", (HttpContext ctx, Snapshot state) => Authorized(ctx, (db, tx, space, _) =>
{
    if (state.Revision is null or < 0 || state.Works is null || state.Works.Count > 10000 ||
        state.Works.Any(p => p.Key < 1 || p.Value is not {} w || (w.Mark == null && w.Rating == null)
        || w.Mark is < 1 or > 7 || !SharedProfile.ValidScore(w.Rating))) return Results.BadRequest();
    // 旧端只提交标记和评分。偏好单独保存，但与标记和评分共用同一事务和版本号。
    string? profile = null;
    if (state.Protocol == 2)
    {
        if (state.Profile?.IsValid() != true) return Results.BadRequest();
        string next = JsonSerializer.Serialize(state.Profile, JsonSerializerOptions.Web);
        string old = (string?)Query(db, tx, "SELECT profile FROM space_profiles WHERE space=$a", space) ?? SharedProfile.Empty;
        if (next != old) profile = next;
    }
    else if (state.Protocol != null || state.Profile != null) return Results.BadRequest();
    var revision = Query(db, tx, """
        UPDATE spaces SET revision=revision+(works<>$a OR $b), works=$a
        WHERE id=$c AND revision=$d AND publicId=$e RETURNING revision
        """, JsonSerializer.Serialize(new SortedDictionary<int, Work?>(state.Works), JsonSerializerOptions.Web),
        profile != null, space, state.Revision.Value, state.Space ?? "");
    if (revision == null) return Results.Conflict();
    if (profile != null)
        Query(db, tx, "INSERT INTO space_profiles VALUES ($a,$b) ON CONFLICT(space) DO UPDATE SET profile=excluded.profile", space, profile);
    return Results.Ok(new { revision });
}));
app.Run();

SqliteConnection Open() { var db = new SqliteConnection(connectionString); db.Open(); return db; }
IResult InTransaction(Func<SqliteConnection, SqliteTransaction, IResult> action, bool readOnly = false)
{
    using var db = Open();
    using var tx = db.BeginTransaction(deferred: readOnly);
    var result = action(db, tx);
    tx.Commit();
    return result;
}
IResult Authorized(HttpContext ctx, Func<SqliteConnection, SqliteTransaction, long, string, IResult> action, bool readOnly = false)
{
    var header = ctx.Request.Headers.Authorization.ToString();
    if (!header.StartsWith("Bearer ", StringComparison.Ordinal) || header.Length != 71) return Results.Unauthorized();
    var key = Key(header[7..]);
    return InTransaction((db, tx) => Query(db, tx, "SELECT space FROM devices WHERE key=$a", key) is long space
        ? action(db, tx, space, key) : Results.Unauthorized(), readOnly);
}
static bool Full(SqliteConnection db, SqliteTransaction tx, long space) =>
    Convert.ToInt64(Query(db, tx, "SELECT count(*) FROM devices WHERE space=$a", space)) >= maxDevicesPerSpace;

static IResult Device(SqliteConnection db, SqliteTransaction tx, long space, string? name)
{
    string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    AddDevice(db, tx, space, name, Key(token));
    return Results.Ok(new { token });
}
static void AddDevice(SqliteConnection db, SqliteTransaction tx, long space, string? name, string key)
{
    Query(db, tx, "INSERT INTO devices VALUES ($a,$b)", key, space);
    Query(db, tx, "INSERT INTO device_info VALUES ($a,$b,$c)", Guid.NewGuid().ToString("N"), key,
        name?.Trim() is { Length: > 0 and <= 40 } n && !n.Any(char.IsControl) ? n : "已配对设备");
}
static string Key(string token) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(token)));
static object? Query(SqliteConnection db, SqliteTransaction tx, string sql, params object[] args)
{
    using var cmd = db.CreateCommand();
    cmd.Transaction = tx; cmd.CommandText = sql;
    for (int i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue("$" + (char)('a' + i), args[i]);
    return cmd.ExecuteScalar();
}
record Register(string? Name);
record Revoke(string Id);
record Invitation(string? Code, string? Name);
record Work(int? Mark, double? Rating);
record Snapshot(string? Space, long? Revision, Dictionary<int, Work?>? Works, int? Protocol, SharedProfile? Profile);
// 空值是用户主动清除；字段缺失则不是一份完整的选择。
record Habits(int? Completion, [property: JsonRequired] double? LikeFrom, [property: JsonRequired] double? DislikeThrough);
record Preference([property: JsonRequired] int? Attitude, bool? ExcludeFromLearning);
record SharedProfile(Habits? Habits, SortedDictionary<int, Preference?>? Works)
{
    public static readonly string Empty = JsonSerializer.Serialize(
        new SharedProfile(new Habits(0, null, null), new()), JsonSerializerOptions.Web);

    public static bool ValidScore(double? score) =>
        score is null || score is >= .5 and <= 10 && score * 2 == Math.Round(score.Value * 2);

    public bool IsValid() =>
        Habits?.Completion is >= 0 and <= 2 && ValidScore(Habits.LikeFrom) && ValidScore(Habits.DislikeThrough)
        && !(Habits.DislikeThrough >= Habits.LikeFrom)
        && Works is { Count: <= 10000 } && Works.All(p => p.Key > 0 &&
            p.Value is { ExcludeFromLearning: not null, Attitude: null or >= -1 and <= 1 } w &&
            (w.Attitude != null || w.ExcludeFromLearning == true));
}
