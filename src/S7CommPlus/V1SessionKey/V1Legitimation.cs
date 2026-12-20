using System.Text;

namespace S7CommPlus.V1SessionKey;


/// <summary>
/// The password legitimation blob of a V1 SessionKey session (s7commplus
/// <c>v1_session_key/legitimation.py</c>, after HarpoS7): the "BEEF" fragments around the seed,
/// the SHA-1 of the password and the challenge, encrypted as in the SessionKey blob.
/// </summary>
static class V1Legitimation {
    private const long DEADBEEF = 3735928559L;
    private const int FRAGMENT_METADATA_LENGTH = 12;
    private const int SEED_METADATA_LENGTH = 64;


    private static void Fragment(byte[] buf, int offset, int index, int length) {
        Bytes.PutLeInt(buf, offset, DEADBEEF);
        Bytes.PutLeInt(buf, offset + 4, index);
        Bytes.PutLeInt(buf, offset + 8, length);
    }

    private static void SeedMetadata(byte[] buf, byte[] publicKey, KeyFamily family, byte[] symmetricKey) {
        int seedLength = family.encryptedSeedLength;
        Bytes.PutLeInt(buf, 0, DEADBEEF);
        Bytes.PutLeInt(buf, 4, SEED_METADATA_LENGTH + seedLength);
        Bytes.PutLeInt(buf, 8, 1);
        Bytes.PutLeInt(buf, 12, 2);
        buf[21] = 4;
        Array.Copy(BlobMetadata.KeyId(publicKey), 0, buf, 28, 8);
        Bytes.PutLeInt(buf, 36, family.publicKeyFlags);
        Bytes.PutLeInt(buf, 40, 0);
        Array.Copy(BlobMetadata.KeyId(symmetricKey), 0, buf, 44, 8);
        Bytes.PutLeInt(buf, 52, family.SymmetricKeyFlagsLegitimation());
        Bytes.PutLeInt(buf, 56, 0);
        Bytes.PutLeInt(buf, 60, seedLength);
    }

    internal static byte[] RealPlc(byte[] challenge, byte[] publicKey, KeyFamily family, byte[] sessionKey, string password,
            Bytes.RandomSource random) {
        byte[] passwordHash = Bytes.Sha1(password.JGetBytes(Encoding.UTF8));
        byte[] challengeKey = KeyDerivation.LegitimationChallengeKey(sessionKey);
        byte[] key2 = Bytes.Concat(passwordHash, J.CopyOf(challenge, 20));
        byte[] blob = new byte[180 + 68];
        SeedMetadata(blob, publicKey, family, challengeKey);
        int offset = SEED_METADATA_LENGTH;
        RealPlcAuthenticator auth = new RealPlcAuthenticator(challengeKey, key2, random);
        offset += auth.WriteSeed(blob, offset, publicKey);
        Fragment(blob, offset, 0, 16 + 48);
        offset += FRAGMENT_METADATA_LENGTH;
        offset += auth.EncryptFullBlocks(blob, offset, new byte[20]);
        Fragment(blob, offset, 1, auth.Key2LeftoverLength() + 16);
        offset += FRAGMENT_METADATA_LENGTH;
        offset += auth.EncryptFinalBlock(blob, offset);
        Fragment(blob, offset, 2, 0);
        return blob;
    }

    internal static byte[] Plcsim(byte[] challenge, byte[] publicKey, byte[] sessionKey, string password, Bytes.RandomSource random) {
        byte[] passwordHash = Bytes.Sha1(password.JGetBytes(Encoding.UTF8));
        byte[] symmetricKey = KeyDerivation.LegitimationChallengeKey(sessionKey);
        byte[] challengeKey = KeyDerivation.ChallengeEncryptionKey(symmetricKey);
        byte[] seed = V1SessionKey.Plcsim.EncryptSeed(publicKey, challengeKey, V1SessionKey.Plcsim.RandomScalar(random));
        byte[] iv = random.Next(16);
        byte[] blob = new byte[KeyFamily.PLCSIM.blobLength + 68];
        SeedMetadata(blob, publicKey, KeyFamily.PLCSIM, symmetricKey);
        int offset = SEED_METADATA_LENGTH;
        Array.Copy(seed, 0, blob, offset, V1SessionKey.Plcsim.SEED_LENGTH);
        offset += V1SessionKey.Plcsim.SEED_LENGTH;
        Fragment(blob, offset, 0, 64);
        offset += FRAGMENT_METADATA_LENGTH;
        Array.Copy(iv, 0, blob, offset, 16);
        offset += 16;
        AesGcm24 gcm = new AesGcm24(challengeKey);
        gcm.Start(iv);
        Array.Copy(gcm.Encrypt(new byte[16]), 0, blob, offset, 16);
        offset += 16;
        Array.Copy(gcm.Encrypt(Bytes.Concat(J.CopyOf(passwordHash, 20), J.CopyOf(challenge, 12))), 0, blob, offset, 32);
        offset += 32;
        Fragment(blob, offset, 1, 24);
        offset += FRAGMENT_METADATA_LENGTH;
        Array.Copy(gcm.Encrypt(J.CopyOfRange(challenge, 12, 20)), 0, blob, offset, 8);
        offset += 8;
        Array.Copy(gcm.Tag(), 0, blob, offset, 16);
        Fragment(blob, offset + 16, 2, 0);
        return blob;
    }
}
