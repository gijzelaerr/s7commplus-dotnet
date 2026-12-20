using BigInteger = Org.BouncyCastle.Math.BigInteger;
using System.Text;

namespace S7CommPlus.V1SessionKey;


/// <summary>The 60-byte seed of the real-PLC blob and the keys derived from it (s7commplus <c>real_plc/seed.py</c>).</summary>
static class Seed {
    internal const int KEY1_LENGTH = 24;
    internal const int LENGTH = 60;
    internal const int PUBLIC_KEY_LENGTH = 40;
    private static readonly BigInteger PRE_SEED_KEY = new BigInteger("800697627298666837595023");
    private static readonly long[] KEY_PLAINTEXTS = {
        J.ParseUnsignedLong("17292900584521229565"), 2357142351736160020L, 6991846048821249604L,
        J.ParseUnsignedLong("18408682098335469276"), J.ParseUnsignedLong("14260806390857550561"), 3090237153465963510L
    };
    private static readonly long[] SEED_MASK_PLAINTEXTS = {
        J.ParseUnsignedLong("17720009123583463153"), J.ParseUnsignedLong("17637556205280828698"),
        J.ParseUnsignedLong("12534467884206204126")
    };


    /// <summary>The challenge key, the checksum key and the checksum multiplier.</summary>
    internal sealed record BlobKeys(byte[] ChallengeKey, byte[] ChecksumKey, BigInteger HashKey) {}

    internal static BigInteger PreSeed(byte[] key1) {
        if (key1.Length < KEY1_LENGTH) {
            throw new ArgumentException("key1 too small");
        }
        long[] blocks = {Bytes.LeLong(key1, 0), Bytes.LeLong(key1, 8), Bytes.LeLong(key1, 16)};
        return Present.EncryptBlocks(blocks, new BigInteger[] {PRE_SEED_KEY, PRE_SEED_KEY, PRE_SEED_KEY});
    }

    internal static BigInteger SeedMask(BigInteger sharedX) {
        BigInteger[] halves = Present.KeyHalves(sharedX);
        return Present.EncryptBlocks(SEED_MASK_PLAINTEXTS, new BigInteger[] {halves[0], halves[0], halves[1]});
    }

    internal static void Write(byte[] destination, int offset, byte[] publicKey, BigInteger preSeed, Bytes.RandomSource random) {
        if (publicKey.Length < PUBLIC_KEY_LENGTH) {
            throw new ArgumentException("public key too small");
        }
        byte[] blinding = random.Next(20);
        BigInteger scalar;
        BigInteger ephemeral;
        do {
            scalar = Curve.LadderScalar(random.Next(20));
            ephemeral = Curve.XMultiply(scalar, Curve.GENERATOR_X);
        } while (ephemeral.SignValue == 0);
        BigInteger shared = Curve.XMultiply(scalar, Bytes.Le(publicKey, 0, 20));
        Array.Copy(Bytes.ToLe(preSeed.Xor(SeedMask(shared)), 20), 0, destination, offset, 20);
        Array.Copy(Bytes.ToLe(ephemeral, 20), 0, destination, offset + 20, 20);
        Array.Copy(blinding, 0, destination, offset + 40, 20);
    }

    internal static BlobKeys DeriveKeys(BigInteger preSeed) {
        BigInteger[] halves = Present.KeyHalves(preSeed);
        byte[] derived = new byte[48];
        for (int i = 0; i < 6; i++) {
            Bytes.PutLeLong(derived, 8 * i, Present.Encrypt(KEY_PLAINTEXTS[i], i < 3 ? halves[0] : halves[1]));
        }
        return new BlobKeys(J.CopyOfRange(derived, 0, 16), J.CopyOfRange(derived, 16, 32),
                Bytes.Le(derived, 32, 48));
    }
}
