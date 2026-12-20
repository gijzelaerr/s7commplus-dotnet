using System.Text;

namespace S7CommPlus.V1SessionKey;

/// <summary>The 48-byte header of the SecurityKeyEncryptedKey blob (s7commplus <c>blob_metadata.py</c>).</summary>
static class BlobMetadata {
    internal const int LENGTH = 48;
    private const long MAGIC = 4276215469L;


    /// <summary>SHA-256 over the first 24 key bytes and "DERIVE", truncated to 8 bytes (HarpoS7 DeriveKeyId).</summary>
    internal static byte[] KeyId(byte[] key) {
        if (key.Length < 24) {
            throw new ArgumentException("key must be at least 24 bytes");
        }
        return J.CopyOf(Bytes.Sha256(J.CopyOf(key, 24), Encoding.ASCII.GetBytes("DERIVE")), 8);
    }

    internal static int Write(byte[] blob, byte[] publicKey, byte[] symmetricKey, KeyFamily family) {
        if (publicKey.Length < family.publicKeyLength) {
            throw new ArgumentException("public key too short for family " + family);
        }
        Bytes.PutLeInt(blob, 0, MAGIC);
        Bytes.PutLeInt(blob, 4, family.blobLength);
        Bytes.PutLeInt(blob, 8, 1);
        Bytes.PutLeInt(blob, 12, 1);
        Array.Copy(KeyId(symmetricKey), 0, blob, 16, 8);
        Bytes.PutLeInt(blob, 24, family.symmetricKeyFlags);
        Bytes.PutLeInt(blob, 28, 0);
        Array.Copy(KeyId(publicKey), 0, blob, 32, 8);
        Bytes.PutLeInt(blob, 40, family.publicKeyFlags);
        Bytes.PutLeInt(blob, 44, 0);
        return LENGTH;
    }
}
