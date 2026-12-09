using System.Security.Cryptography;

namespace Momoko.Launcher.Hooks;

// Hook 包的加密（与 Momoko 的 pkg/clientpack 相同）：
//   - 整个包用这个版本的密钥加密（AES-256-GCM），Momoko 发来的是 12 字节 nonce 后接密文与 16 字节校验；
//   - 申请密钥时生成 32 字节会话密钥，用这个版本的 RSA 公钥（PKIX DER 的 base64）加密（RSA-OAEP，SHA-256）；
//   - 回来的版本密钥用会话密钥加密（AES-256-GCM，附加数据为版本 id），同样是 nonce 后接密文。
// 会话密钥与版本密钥只在内存里，用完清零。
internal static class HookCrypto
{
    public const int KeySize=32;
    private const int NonceSize=12;
    private const int TagSize=16;

    // 回会话密钥与申请密钥的 request（base64）。
    public static (byte[] Session,string Request) NewKeyRequest(string publicKey)
    {
        byte[] der;
        try{der=Convert.FromBase64String(publicKey);}
        catch(FormatException error){throw new InvalidDataException("Momoko 发来的启动组件公钥无效。",error);}
        using var rsa=RSA.Create();
        try{rsa.ImportSubjectPublicKeyInfo(der,out _);}
        catch(CryptographicException error){throw new InvalidDataException("Momoko 发来的启动组件公钥无效。",error);}
        var session=RandomNumberGenerator.GetBytes(KeySize);
        return (session,Convert.ToBase64String(rsa.Encrypt(session,RSAEncryptionPadding.OaepSHA256)));
    }

    // 用会话密钥解开 Momoko 回的版本密钥。
    public static byte[] OpenKey(byte[] session,string sealedKey,string id)
    {
        byte[] data;
        try{data=Convert.FromBase64String(sealedKey);}
        catch(FormatException error){throw new InvalidDataException("Momoko 回的启动组件密钥无效。",error);}
        var key=Open(session,data,System.Text.Encoding.UTF8.GetBytes(id));
        if(key.Length!=KeySize)
        {
            CryptographicOperations.ZeroMemory(key);
            throw new InvalidDataException("Momoko 回的启动组件密钥无效。");
        }
        return key;
    }

    // 用版本密钥解开整个包。
    public static byte[] OpenPackage(byte[] key,byte[] sealedPackage)=>Open(key,sealedPackage,null);

    private static byte[] Open(byte[] key,byte[] data,byte[]? associated)
    {
        if(data.Length<NonceSize+TagSize)throw new InvalidDataException("启动组件解密失败。");
        var plain=new byte[data.Length-NonceSize-TagSize];
        using var aes=new AesGcm(key,TagSize);
        try
        {
            aes.Decrypt(data.AsSpan(0,NonceSize),data.AsSpan(NonceSize,plain.Length),data.AsSpan(data.Length-TagSize),plain,associated);
        }
        catch(CryptographicException error){throw new InvalidDataException("启动组件解密失败。",error);}
        return plain;
    }
}
