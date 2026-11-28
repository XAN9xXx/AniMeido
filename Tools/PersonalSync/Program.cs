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
app.MapPost("/spaces", () => InTransaction((db, tx) =>
{
    long space = Convert.ToInt64(Query(db, tx, "INSERT INTO spaces(publicId) VALUES ($a) RETURNING id", Guid.NewGuid().ToString("N")));
    return Device(db, tx, space);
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
    return Device(db, tx, Convert.ToInt64(space));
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
static IResult Device(SqliteConnection db, SqliteTransaction tx, long space)
{
    string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    Query(db, tx, "INSERT INTO devices VALUES ($a,$b)", Key(token), space);
    return Results.Ok(new { token });
}
static string Key(string token) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(token)));
static object? Query(SqliteConnection db, SqliteTransaction tx, string sql, params object[] args)
{
    using var cmd = db.CreateCommand();
    cmd.Transaction = tx; cmd.CommandText = sql;
    for (int i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue("$" + (char)('a' + i), args[i]);
    return cmd.ExecuteScalar();
}
record Invitation(string? Code);
record Work(int? Mark, double? Rating);
record Snapshot(string? Space, long? Revision, Dictionary<int, Work?>? Works);
