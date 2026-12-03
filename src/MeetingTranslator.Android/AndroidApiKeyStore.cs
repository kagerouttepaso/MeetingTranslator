using System.Security.Cryptography;
using System.Text;
using Android.Content;
using Android.Security.Keystore;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;
using MeetingTranslator.Core;

namespace MeetingTranslator.Android;

internal sealed class AndroidApiKeyStore(Context context) : IApiKeyStore
{
    private const string Provider = "AndroidKeyStore";
    private const string Alias = "MeetingTranslator.Gemini";
    private const string Preference = "gemini-api-key";
    private const int IvLength = 12;
    private const int TagBits = 128;

    private ISharedPreferences Preferences =>
        context.GetSharedPreferences("meeting-translator", FileCreationMode.Private)!;

    public string? Load()
    {
        var saved = Preferences.GetString(Preference, null);
        if (saved is null)
            return null;

        var encrypted = Convert.FromBase64String(saved);
        if (encrypted.Length <= IvLength + TagBits / 8)
            throw new CryptographicException("保存したキーの暗号データが不正です。");

        using var store = OpenStore();
        using var key = store.GetKey(Alias, null) ?? throw new CryptographicException("復号鍵がありません。");
        using var cipher = Cipher.GetInstance("AES/GCM/NoPadding")!;
        using var parameters = new GCMParameterSpec(TagBits, encrypted[..IvLength]);
        cipher.Init(Javax.Crypto.CipherMode.DecryptMode, key, parameters);
        byte[] clear = cipher.DoFinal(encrypted, IvLength, encrypted.Length - IvLength)!;
        try
        {
            return Encoding.UTF8.GetString(clear);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
        }
    }

    public void Save(string apiKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        using var store = OpenStore();
        using var key = store.GetKey(Alias, null) ?? GenerateKey();
        using var cipher = Cipher.GetInstance("AES/GCM/NoPadding")!;

        // 暗号化のたびに Keystore の Cipher が新しい IV を生成する。
        cipher.Init(Javax.Crypto.CipherMode.EncryptMode, key);
        var iv = cipher.GetIV()!;
        if (iv.Length != IvLength)
            throw new CryptographicException("暗号化で使用した IV の長さが不正です。");

        byte[] clear = Encoding.UTF8.GetBytes(apiKey);
        try
        {
            byte[] encrypted = [..iv, ..cipher.DoFinal(clear)!];
            using var edit = Preferences.Edit()!;
            if (!edit.PutString(Preference, Convert.ToBase64String(encrypted))!.Commit())
                throw new IOException("暗号化したキーを書き込めませんでした。");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
        }
    }

    public void Delete()
    {
        using var edit = Preferences.Edit()!;
        if (!edit.Remove(Preference)!.Commit())
            throw new IOException("暗号化したキーを削除できませんでした。");
    }

    private static KeyStore OpenStore()
    {
        var store = KeyStore.GetInstance(Provider)!;
        store.Load(null);
        return store;
    }

    private static ISecretKey GenerateKey()
    {
        // AES 鍵をアプリに取り出さず、Keystore 内で生成して使う。
        using var builder = new KeyGenParameterSpec.Builder(Alias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt);
        using var options = builder.SetKeySize(256)
            .SetBlockModes(KeyProperties.BlockModeGcm)
            .SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)
            .Build();
        using var generator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, Provider)!;
        generator.Init(options);
        return generator.GenerateKey()!;
    }
}
