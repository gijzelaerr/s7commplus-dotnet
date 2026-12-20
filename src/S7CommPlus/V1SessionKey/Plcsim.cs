using BigInteger = Org.BouncyCastle.Math.BigInteger;
using System.Text;

namespace S7CommPlus.V1SessionKey;


/// <summary>The PLCSIM blob (key family 03): an ECIES seed over P-256 and AES-GCM (s7commplus <c>plcsim/</c>).</summary>
static class Plcsim {
    internal const int SEED_LENGTH = 96;


    internal static BigInteger RandomScalar(Bytes.RandomSource random) {
        while (true) {
            BigInteger scalar = new BigInteger(1, random.Next(32));
            if (scalar.SignValue > 0 && scalar.CompareTo(P256.N) < 0) {
                return scalar;
            }
        }
    }

    internal static byte[] EncryptSeed(byte[] publicKey, byte[] challengeKey, BigInteger scalar) {
        if (publicKey.Length != 64) {
            throw new ArgumentException("public key must be 64 bytes");
        }
        BigInteger[] peer = {new BigInteger(1, J.CopyOf(publicKey, 32)), new BigInteger(1, J.CopyOfRange(publicKey, 32, 64))};
        if (!P256.OnCurve(peer)) {
            throw new ArgumentException("public key is not a P-256 point");
        }
        BigInteger[] ephemeral = P256.Multiply(scalar, P256.G);
        byte[] ephemeralXy = Bytes.Concat(Bytes.ToBe(ephemeral[0], 32), Bytes.ToBe(ephemeral[1], 32));
        byte[] sharedX = Bytes.ToBe(P256.Multiply(scalar, peer)[0], 32);
        byte[] reversed = new byte[32];
        for (int i = 0; i < 32; i++) {
            reversed[i] = sharedX[31 - i];
        }
        byte[] keyIv = KeyDerivation.SeedEncryptionKeyAndIv(reversed, ephemeralXy);
        AesGcm24 gcm = new AesGcm24(J.CopyOf(keyIv, 16));
        gcm.Start(J.CopyOfRange(keyIv, 32, 48));
        byte[] encrypted = gcm.Encrypt(challengeKey);
        return Bytes.Concat(ephemeralXy, encrypted, gcm.Tag());
    }

    /// <summary>The 216-byte blob and the session key.</summary>
    internal static byte[][] Authenticate(byte[] challenge, byte[] publicKey, Bytes.RandomSource random) {
        byte[] key1 = random.Next(24);
        byte[] key2 = random.Next(24);
        byte[] iv = random.Next(16);
        return Authenticate(challenge, publicKey, key1, key2, iv, RandomScalar(random));
    }

    internal static byte[][] Authenticate(byte[] challenge, byte[] publicKey, byte[] key1, byte[] key2, byte[] iv, BigInteger scalar) {
        byte[] challengeKey = KeyDerivation.ChallengeEncryptionKey(key2);
        byte[] blob = new byte[KeyFamily.PLCSIM.blobLength];
        int offset = BlobMetadata.Write(blob, publicKey, key1, KeyFamily.PLCSIM);
        byte[] seed = EncryptSeed(publicKey, challengeKey, scalar);
        Array.Copy(seed, 0, blob, offset, SEED_LENGTH);
        offset += SEED_LENGTH;
        Array.Copy(iv, 0, blob, offset, 16);
        offset += 16;
        AesGcm24 gcm = new AesGcm24(challengeKey);
        gcm.Start(iv);
        byte[] encrypted = Bytes.Concat(gcm.Encrypt(J.CopyOfRange(challenge, 2, 18)), gcm.Encrypt(key1));
        Array.Copy(encrypted, 0, blob, offset, encrypted.Length);
        offset += encrypted.Length;
        Array.Copy(gcm.Tag(), 0, blob, offset, 16);
        return new byte[][] {blob, KeyDerivation.SessionKey(key1, challenge)};
    }
}
