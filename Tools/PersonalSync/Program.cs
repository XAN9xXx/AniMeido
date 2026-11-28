using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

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
var app = builder.Build();
using (var store = Open())
{
    using var init = store.CreateCommand();
    init.CommandText = """
        CREATE TABLE IF NOT EXISTS spaces(id INTEGER PRIMARY KEY, publicId TEXT NOT NULL UNIQUE, revision INTEGER NOT NULL DEFAULT 0, works TEXT NOT NULL DEFAULT '{}');
        CREATE TABLE IF NOT EXISTS devices(key TEXT PRIMARY KEY, space INTEGER NOT NULL REFERENCES spaces(id));
        CREATE TABLE IF NOT EXISTS device_info(id TEXT PRIMARY KEY, key TEXT NOT NULL UNIQUE REFERENCES devices(key) ON DELETE CASCADE, name TEXT NOT NULL);
        INSERT INTO device_info SELECT lower(hex(randomblob(16))), key, '已配对设备' FROM devices WHERE key NOT IN (SELECT key FROM device_info);
        CREATE TABLE IF NOT EXISTS recovery_codes(space INTEGER PRIMARY KEY REFERENCES spaces(id), verifier TEXT NOT NULL UNIQUE);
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
app.MapPost("/spaces", (Register registration) => InTransaction((db, tx) =>
{
    long space = Convert.ToInt64(Query(db, tx, "INSERT INTO spaces(publicId) VALUES ($a) RETURNING id", Guid.NewGuid().ToString("N")));
    return Device(db, tx, space, registration.Name);
}));
app.MapPost("/invites", (HttpContext ctx) => Authorized(ctx, (db, tx, _, key) =>
{
    string code = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
    Query(db, tx, "DELETE FROM invites WHERE expires <= unixepoch() OR issuer=$a", key);
    Query(db, tx, "INSERT INTO invites VALUES ($a,$b,unixepoch()+300)", code, key);
    return Results.Ok(new { code });
}));
app.MapPost("/join", (Invitation invitation) => InTransaction((db, tx) =>
{
    if (invitation.Code?.Length != 16) return Results.BadRequest();
    object? space = Query(db, tx, "SELECT d.space FROM invites i JOIN devices d ON d.key=i.issuer WHERE code=$a AND expires>unixepoch()", invitation.Code);
    if (space is null) return Results.NotFound();
    Query(db, tx, "DELETE FROM invites WHERE code=$a", invitation.Code);
    return Device(db, tx, Convert.ToInt64(space), invitation.Name);
}));
app.MapPost("/recovery-code", (HttpContext ctx, RecoveryCode request) => Authorized(ctx, (db, tx, space, _) =>
{
    if (!IsHex(request.Code, 32)) return Results.BadRequest();
    Query(db, tx, "INSERT INTO recovery_codes VALUES ($a,$b) ON CONFLICT(space) DO UPDATE SET verifier=excluded.verifier",
        space, Key(request.Code.ToUpperInvariant()));
    return Results.Ok();
}));
app.MapPost("/recover", (RecoveryClaim claim) => InTransaction((db, tx) =>
{
    if (!IsHex(claim.Code, 32) || !IsHex(claim.DeviceKey, 64)) return Results.BadRequest();
    var verifier = Key(claim.Code.ToUpperInvariant());
    if (Query(db, tx, "SELECT space FROM recovery_codes WHERE verifier=$a", verifier) is not long space)
        return Results.NotFound();
    var key = claim.DeviceKey.ToUpperInvariant();
    if (Query(db, tx, "SELECT 1 FROM devices WHERE key=$a", key) != null) return Results.BadRequest();
    // 新设备已在本地安全保存凭证，回包丢失也不影响它再次访问。旧邀请随签发设备一并删除。
    Query(db, tx, "DELETE FROM recovery_codes WHERE space=$a", space);
    Query(db, tx, "DELETE FROM devices WHERE space=$a", space);
    AddDevice(db, tx, space, claim.Name, key);
    return Results.Ok();
}));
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
}));
app.MapPost("/devices/revoke", (HttpContext ctx, Revoke target) => Authorized(ctx, (db, tx, space, key) =>
{
    if (!Guid.TryParseExact(target.Id, "N", out _)) return Results.BadRequest();
    var found = Query(db, tx, "DELETE FROM devices WHERE space=$a AND key<>$b AND key=(SELECT key FROM device_info WHERE id=$c) RETURNING 1", space, key, target.Id);
    return found is null ? Results.NotFound() : Results.Ok();
}));
app.MapPost("/disconnect", (HttpContext ctx) => Authorized(ctx, (db, tx, _, key) =>
{
    Query(db, tx, "DELETE FROM devices WHERE key=$a", key);
    return Results.Ok();
}));
app.MapGet("/state", (HttpContext ctx) => Authorized(ctx, (db, tx, space, _) =>
{
    long revision = Convert.ToInt64(Query(db, tx, "SELECT revision FROM spaces WHERE id=$a", space));
    string json = (string)Query(db, tx, "SELECT works FROM spaces WHERE id=$a", space)!;
    return Results.Ok(new { space = (string)Query(db, tx, "SELECT publicId FROM spaces WHERE id=$a", space)!, revision, works = JsonSerializer.Deserialize<JsonElement>(json) });
}));
app.MapPost("/state", (HttpContext ctx, Snapshot state) => Authorized(ctx, (db, tx, space, _) =>
{
    if (state.Revision is null or < 0 || state.Works is null || state.Works.Count > 10000 ||
        state.Works.Any(p => p.Key < 1 || p.Value is not {} w || (w.Mark == null && w.Rating == null)
        || w.Mark is < 1 or > 7 || w.Rating is {} r && (r is < .5 or > 10 || r * 2 != Math.Round(r * 2)))) return Results.BadRequest();
    var revision = Query(db, tx, "UPDATE spaces SET revision=revision+(works<>$a), works=$a WHERE id=$b AND revision=$c AND publicId=$d RETURNING revision",
        JsonSerializer.Serialize(new SortedDictionary<int, Work?>(state.Works), JsonSerializerOptions.Web), space, state.Revision.Value, state.Space ?? "");
    return revision is null ? Results.Conflict() : Results.Ok(new { revision });
}));
app.Run();

SqliteConnection Open() { var db = new SqliteConnection(connectionString); db.Open(); return db; }
IResult InTransaction(Func<SqliteConnection, SqliteTransaction, IResult> action)
{
    using var db = Open();
    using var tx = db.BeginTransaction();
    var result = action(db, tx);
    tx.Commit();
    return result;
}
IResult Authorized(HttpContext ctx, Func<SqliteConnection, SqliteTransaction, long, string, IResult> action)
{
    var header = ctx.Request.Headers.Authorization.ToString();
    if (!header.StartsWith("Bearer ", StringComparison.Ordinal) || header.Length != 71) return Results.Unauthorized();
    var key = Key(header[7..]);
    return InTransaction((db, tx) => Query(db, tx, "SELECT space FROM devices WHERE key=$a", key) is long space
        ? action(db, tx, space, key) : Results.Unauthorized());
}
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
static bool IsHex(string? text, int length) => text?.Length == length && text.All(Uri.IsHexDigit);
static string Key(string token) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(token)));
static object? Query(SqliteConnection db, SqliteTransaction tx, string sql, params object[] args)
{
    using var cmd = db.CreateCommand();
    cmd.Transaction = tx; cmd.CommandText = sql;
    for (int i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue("$" + (char)('a' + i), args[i]);
    return cmd.ExecuteScalar();
}
record RecoveryCode(string Code);
record RecoveryClaim(string Code, string DeviceKey, string? Name);
record Register(string? Name);
record Revoke(string Id);
record Invitation(string? Code, string? Name);
record Work(int? Mark, double? Rating);
record Snapshot(string? Space, long? Revision, Dictionary<int, Work?>? Works);
