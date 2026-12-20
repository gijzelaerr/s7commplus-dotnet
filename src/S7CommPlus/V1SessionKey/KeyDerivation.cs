using System.Text;

namespace S7CommPlus.V1SessionKey;


/// <summary>Key derivations of the V1 SessionKey handshake (s7commplus <c>key_derivation.py</c>).</summary>
static class KeyDerivation {

    internal static byte[] ChallengeEncryptionKey(byte[] randomKey) {
        byte[] magic = new byte[16];
        Bytes.PutLeInt(magic, 0, 67305985L);
        Bytes.PutLeInt(magic, 4, 134678021L);
        Bytes.PutLeInt(magic, 8, 202050057L);
        Bytes.PutLeInt(magic, 12, 986637L);
        return J.CopyOf(Bytes.Sha256(J.CopyOf(randomKey, 24), magic), 16);
    }

    internal static byte[] SeedEncryptionKeyAndIv(byte[] a2, byte[] a3) {
        byte[] reversed = new byte[32];
        for (int i = 0; i < 32; i++) {
            reversed[i] = a2[31 - i];
        }
        byte[] output = new byte[48];
        for (int offset = 0; offset < 48; offset += 32) {
            byte[] digest = Bytes.Sha256(reversed, J.CopyOf(a3, 64), new byte[] {(byte) offset});
            Array.Copy(digest, 0, output, offset, Math.Min(48 - offset, 32));
        }
        return output;
    }

    internal static byte[] LegitimationChallengeKey(byte[] sessionKey) {
        byte[] digest = Bytes.Sha256(J.CopyOf(sessionKey, 24), "MISTRUST".JGetBytes(Encoding.ASCII));
        return J.CopyOfRange(digest, 4, 28);
    }

    /// <summary>The 24-byte session key: HMAC-SHA256 under key, over the challenge fingerprint and challenge bytes 2..18.</summary>
    internal static byte[] SessionKey(byte[] key, byte[] challenge) {
        byte[] source = Bytes.Concat(Fingerprint.Of(challenge), J.CopyOfRange(challenge, 2, 18));
        return J.CopyOf(Bytes.HmacSha256(J.CopyOf(key, 24), source), 24);
    }
}
