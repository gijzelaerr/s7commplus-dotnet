using System.Text;

namespace S7CommPlus.V1SessionKey;


/// <summary>
/// The S7CommPlus V1 SessionKey handshake: the SecurityKeyEncryptedKey blob that V1 firmware
/// without TLS requires, the 24-byte session key that then seals every frame (HMAC-SHA256), and the
/// password legitimation that follows it.
///
/// Ported from s7commplus <c>v1_session_key</c>, itself a port of the legacy-challenge half of
/// &lt;a href="https://github.com/bonk-dev/HarpoS7"&gt;HarpoS7&lt;/a&gt; (MIT; see <c>LICENSE-HarpoS7</c>),
/// a clean-room re-implementation of the authentication in Siemens' <c>OMSp_core_managed.dll</c>.
/// </summary>
internal static class SessionKey {

    /// <summary>A blob, the session key it carries, and the key and family it was made for.</summary>
    public sealed record Handshake(byte[] Blob, byte[] SessionKey, byte[] PublicKey, KeyFamily Family) {}

    /// <summary>Builds the handshake blob for a 20-byte challenge and a bundled public key.</summary>
    public static Handshake Authenticate(byte[] challenge, string fingerprint) {
        return Authenticate(challenge, fingerprint, null);
    }

    /// <summary>
    /// As <c>Authenticate(challenge, fingerprint)</c>, with a fixed key2 for a real-PLC family, which a
    /// test emulator needs to know the session key up front; null draws it at random.
    /// </summary>
    public static Handshake Authenticate(byte[] challenge, string fingerprint, byte[]? key2) {
        return Authenticate(challenge, fingerprint, key2, Bytes.SECURE);
    }

    /// <summary>
    /// As <c>Authenticate(challenge, fingerprint, key2)</c>, for a PLC that verifies frames with the key
    /// inside the blob: the session key is key2 itself. A CPU 1215C on FW V4.0 does.
    /// </summary>
    public static Handshake AuthenticateBlobKey(byte[] challenge, string fingerprint, byte[]? key2) {
        byte[] key = key2 != null ? key2[..24] : Bytes.SECURE.Next(24);
        Handshake derived = Authenticate(challenge, fingerprint, key);
        return derived with {SessionKey = key};
    }

    internal static Handshake Authenticate(byte[] challenge, string fingerprint, byte[]? key2, Bytes.RandomSource random) {
        if (challenge.Length < 18) {
            throw new ArgumentException("challenge must be at least 18 bytes");
        }
        KeyFamily family = PublicKeys.Parse(fingerprint).Family;
        byte[] publicKey = PublicKeys.Get(fingerprint);
        if (publicKey == null) {
            throw new ArgumentException("No public key for fingerprint " + fingerprint);
        }
        if (family == KeyFamily.PLCSIM) {
            byte[][] result = Plcsim.Authenticate(challenge, publicKey, random);
            return new Handshake(result[0], result[1], publicKey, family);
        }
        byte[] blob = new byte[family.blobLength];
        RealPlcAuthenticator auth = new RealPlcAuthenticator(null, key2, random);
        int offset = auth.WriteMetadata(blob, publicKey, family);
        offset += auth.WriteSeed(blob, offset, publicKey);
        offset += auth.EncryptFullBlocks(blob, offset, challenge);
        auth.EncryptFinalBlock(blob, offset);
        return new Handshake(blob, KeyDerivation.SessionKey(auth.Key2(), challenge), publicKey, family);
    }

    /// <summary>The session key a real-PLC handshake with this key2 and challenge yields.</summary>
    public static byte[] DeriveSessionKey(byte[] key2, byte[] challenge) {
        return KeyDerivation.SessionKey(key2, challenge);
    }

    /// <summary>The blob that answers a legitimation challenge with a password.</summary>
    public static byte[] LegitimationBlob(byte[] challenge, byte[] publicKey, KeyFamily family, byte[] sessionKey,
            string password) {
        return LegitimationBlob(challenge, publicKey, family, sessionKey, password, Bytes.SECURE);
    }

    internal static byte[] LegitimationBlob(byte[] challenge, byte[] publicKey, KeyFamily family, byte[] sessionKey, string password,
            Bytes.RandomSource random) {
        if (challenge.Length < 20) {
            throw new ArgumentException("challenge must be at least 20 bytes");
        }
        if (family == KeyFamily.PLCSIM) {
            return V1Legitimation.Plcsim(challenge, publicKey, sessionKey, password, random);
        }
        return V1Legitimation.RealPlc(challenge, publicKey, family, sessionKey, password, random);
    }

    /// <summary>The 8-byte key id (HarpoS7 DeriveKeyId) of a public or session key.</summary>
    public static byte[] KeyId(byte[] key) {
        return BlobMetadata.KeyId(key);
    }

    /// <summary>The public-key flags of the SecurityKey struct.</summary>
    public static int PublicKeyFlags(KeyFamily family) {
        return family.PublicKeyFlags();
    }

    /// <summary>The symmetric-key flags of the SecurityKey struct.</summary>
    public static int SymmetricKeyFlags(KeyFamily family) {
        return family.SymmetricKeyFlags();
    }

    internal static byte[] Copy(byte[] data, int length) {
        return J.CopyOf(data, length);
    }
}
