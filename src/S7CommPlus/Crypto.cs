using System.Security.Cryptography;

namespace S7CommPlus;


/// <summary>The hash, HMAC and AES primitives the protocol uses.</summary>
static class Crypto {

    internal static byte[] Sha1(byte[] data) {
        return SHA1.HashData(data);
    }

    internal static byte[] Sha256(byte[] data) {
        return SHA256.HashData(data);
    }

    internal static byte[] HmacSha256(byte[] key, byte[] data) {
        return HMACSHA256.HashData(key, data);
    }

    /// <summary>AES-CBC with PKCS#7 padding.</summary>
    internal static byte[] AesCbcEncrypt(byte[] key, byte[] iv, byte[] plaintext) {
        using Aes aes = Aes.Create();
        aes.Key = key;
        return aes.EncryptCbc(plaintext, iv, PaddingMode.PKCS7);
    }
}
