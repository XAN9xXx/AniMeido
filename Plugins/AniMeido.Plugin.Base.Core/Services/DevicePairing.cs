using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;

namespace AniMeido.Plugin.Base.Services;

public sealed class SyncCredentialFile(string path, Func<byte[], byte[]> protect, Func<byte[], byte[]> unprotect)
{
    internal string? Load()
    {
        byte[] cipher;
        try { cipher = File.ReadAllBytes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        var bytes = unprotect(cipher);
        try { return Encoding.ASCII.GetString(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal void Save(string token)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(token);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllBytes(tmp, protect(bytes)); File.Move(tmp, path, overwrite: false); }
            finally { File.Delete(tmp); }
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void Clear() { if (Directory.Exists(Path.GetDirectoryName(path))) File.Delete(path); }
}

public sealed record SyncDevice(string Id, string Name, bool Current);

public sealed class DevicePairing
{
    private readonly HttpClient _http;
    private readonly SyncCredentialFile _store;
    private Guid? _historyId;
    private sealed record Credential(string Token);
    private sealed record Invitation(string Code);
    public bool Connected => _http.DefaultRequestHeaders.Authorization != null;

    public DevicePairing(HttpClient http, SyncCredentialFile store)
    {
        _http = http; _store = store;
        string? token = store.Load();
        if (token?.IndexOf(':') is int split && split >= 0)
        {
            if (!Guid.TryParseExact(token[(split+1)..], "N", out var id)) throw new InvalidDataException("设备凭证损坏。");
            _historyId = id;
            token = token[..split];
        }
        _http.DefaultRequestHeaders.Authorization = token == null ? null : Bearer(token);
    }

    private static AuthenticationHeaderValue Bearer(string token) => token is { Length: 64 } && token.All(Uri.IsHexDigit)
        ? new("Bearer", token) : throw new InvalidDataException("设备凭证无效。");

    public Task CreateAsync(string name) => ConnectAsync("spaces", new { name });
    public Task JoinAsync(string code, string name)
    {
        var clean = string.Concat(code.Where(c => !char.IsWhiteSpace(c) && c != '-')).ToUpperInvariant();
        if (clean.Length != 16 || !clean.All(Uri.IsHexDigit)) throw new ArgumentException("请输入完整的 16 位配对码。");
        return ConnectAsync("join", new { code = clean, name });
    }
    public string HistoryDirectory(string root) => _historyId is Guid id ? Path.Combine(root, id.ToString("N")) : root;

    public static string NewRecoveryCode() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    public static string NormalizeRecoveryCode(string input)
    {
        var value = string.Concat(input.Where(c => !char.IsWhiteSpace(c) && c != '-')).ToUpperInvariant();
        if (value.Length != 32 || !value.All(Uri.IsHexDigit)) throw new ArgumentException("请输入完整的 32 位恢复码。");
        return value;
    }

    public async Task EnableRecoveryAsync(string code)
    {
        try
        {
            using var result = await _http.PostAsJsonAsync("recovery-code", new { code = NormalizeRecoveryCode(code) });
            result.EnsureSuccessStatusCode();
        }
        catch (Exception ex) when (ex is HttpRequestException { StatusCode: null } or OperationCanceledException)
        {
            throw new InvalidOperationException("未收到启用确认。请保留新旧两份码，在此重试启用同一个新码。", ex);
        }
    }

    public async Task RecoverAsync(string input, string name)
    {
        if (Connected) throw new InvalidOperationException("请先断开已有连接。");
        var code = NormalizeRecoveryCode(input);
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var deviceKey = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(token)));
        var id = Guid.NewGuid();
        // 请求一旦成功旧设备都会失效。因此先落盘新凭证，并与本机过去的同步记录隔离。
        _store.Save($"{token}:{id:N}");
        _historyId = id;
        try
        {
            using var result = await _http.PostAsJsonAsync("recover", new { code, deviceKey, name });
            if (result.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound)
            {
                Forget();
                throw new InvalidOperationException("无法使用这个恢复码。请核对输入，或使用最后一次启用的恢复码。");
            }
            result.EnsureSuccessStatusCode();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            _http.DefaultRequestHeaders.Authorization = Bearer(token);
            throw new InvalidOperationException("未收到恢复确认。请先在「管理设备」检查这台设备是否已连接。", ex);
        }
        _http.DefaultRequestHeaders.Authorization = Bearer(token);
    }
    private async Task ConnectAsync(string route, object data)
    {
        if (Connected) throw new InvalidOperationException("请先断开已有连接。");
        using var response = await _http.PostAsJsonAsync(route, data);
        if (route == "join" && response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException("配对码已失效，请在另一台设备上重新生成。");
        response.EnsureSuccessStatusCode();
        string token = (await response.Content.ReadFromJsonAsync<Credential>())?.Token ?? "";
        var bearer = Bearer(token);
        try { _store.Save(token); }
        catch
        {
            using var cancel = new HttpRequestMessage(HttpMethod.Post, "disconnect");
            cancel.Headers.Authorization = bearer;
            try { using var ignored = await _http.SendAsync(cancel); }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { }
            throw;
        }
        _http.DefaultRequestHeaders.Authorization = bearer;
    }
    public async Task<string> InviteAsync()
    {
        using var response = await _http.PostAsJsonAsync("invites", new {});
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Invitation>())!.Code;
    }
    public async Task<SyncDevice[]> DevicesAsync() =>
        await _http.GetFromJsonAsync<SyncDevice[]>("devices") ?? throw new InvalidDataException();

    public async Task RevokeAsync(string id)
    {
        using var response = await _http.PostAsJsonAsync("devices/revoke", new { id });
        response.EnsureSuccessStatusCode();
    }

    public async Task DisconnectAsync()
    {
        using var response = await _http.PostAsJsonAsync("disconnect", new {});
        if (response.StatusCode != HttpStatusCode.Unauthorized) response.EnsureSuccessStatusCode();
        Forget();
    }

    public void Forget()
    {
        _store.Clear();
        _historyId = null;
        _http.DefaultRequestHeaders.Authorization = null;
    }
}
