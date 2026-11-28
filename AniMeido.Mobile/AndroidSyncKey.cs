using Android.Security.Keystore;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;

namespace AniMeido.Mobile;

internal static class AndroidSyncKey
{
    private const string Alias = "AniMeido.personal-sync.v1";
    private static IKey Open(bool create)
    {
        using var store = KeyStore.GetInstance("AndroidKeyStore")!;
        store.Load(null);
        if (store.GetKey(Alias, null) is {} key) return key;
        if (!create) throw new InvalidDataException("本机的连接密钥已不可用。");
        using var generator = KeyGenerator.GetInstance("AES", "AndroidKeyStore")!;
        using var builder = new KeyGenParameterSpec.Builder(Alias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt);
        builder.SetBlockModes("GCM");
        builder.SetEncryptionPaddings("NoPadding");
        builder.SetKeySize(256);
        using var spec = builder.Build()!;
        generator.Init(spec);
        return generator.GenerateKey()!;
    }

    internal static byte[] Protect(byte[] clear)
    {
        using var key = Open(true);
        using var cipher = Cipher.GetInstance("AES/GCM/NoPadding")!;
        cipher.Init(CipherMode.EncryptMode, key);
        var iv = cipher.GetIV()!;
        if (iv.Length != 12) throw new InvalidDataException("无法保护本机的连接密钥。");
        return [.. iv, .. cipher.DoFinal(clear)!];
    }
    internal static byte[] Unprotect(byte[] data)
    {
        if (data.Length < 28) throw new InvalidDataException("无法读取本机的连接密钥。");
        using var key = Open(false);
        using var cipher = Cipher.GetInstance("AES/GCM/NoPadding")!;
        using var spec = new GCMParameterSpec(128, data[..12]);
        cipher.Init(CipherMode.DecryptMode, key, spec);
        return cipher.DoFinal(data, 12, data.Length - 12)!;
    }
}
