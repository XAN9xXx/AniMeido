using AniMeido.Shared;
using System.Security.Cryptography;
using System.Text.Json;

namespace AniMeido.Plugin.Bangumi;

internal sealed class TokenStore(string path)
{
    public Tokens? Load()
    {
        if (!File.Exists(path)) return null;
        var bytes = WindowsUserProtection.Transform(File.ReadAllBytes(path),false);
        try { return JsonSerializer.Deserialize<Tokens>(bytes) ?? throw new InvalidDataException(); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void Save(Tokens tokens)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(tokens);
        byte[] cipher;
        try { cipher = WindowsUserProtection.Transform(bytes,true); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { File.WriteAllBytes(temp,cipher); File.Move(temp,path,true); }
        finally { File.Delete(temp); }
    }

    public void Clear() { File.Delete(path); }
}
