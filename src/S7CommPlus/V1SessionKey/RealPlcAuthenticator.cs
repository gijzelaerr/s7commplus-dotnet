using BigInteger = Org.BouncyCastle.Math.BigInteger;
using System.Text;

namespace S7CommPlus.V1SessionKey;


/// <summary>
/// The encryption of the real-PLC blob (s7commplus <c>real_plc/authenticator.py</c>, a port of
/// HarpoS7's LegacyAuthenticationScheme): a seed under the PLC's public key, then the challenge and
/// key2 in a counter mode with a GF(2^128) checksum.
/// </summary>
sealed class RealPlcAuthenticator {
    private static readonly BigInteger R = BigInteger.ValueOf(225).ShiftLeft(120);
    private readonly byte[] key1;
    private readonly byte[] key2;
    private byte[] iv;
    private readonly Bytes.RandomSource random;
    private BigInteger hashKey = BigInteger.Zero;
    private BigInteger checksum = BigInteger.Zero;
    private byte[] challengeKey = new byte[16];
    private byte[] checksumKey = new byte[16];
    private long encryptedBytes;

    internal RealPlcAuthenticator(byte[] key1, byte[] key2, Bytes.RandomSource random) {
        this.random = random;
        this.key2 = key2 != null ? key2.ToArray() : random.Next(24);
        this.key1 = key1 != null ? key1.ToArray() : random.Next(24);
        this.iv = random.Next(16);
    }

    internal int Key2LeftoverLength() {
        return key2.Length % 16;
    }

    internal byte[] Key2() {
        return key2.ToArray();
    }

    internal int WriteMetadata(byte[] blob, byte[] publicKey, KeyFamily family) {
        if (family == KeyFamily.PLCSIM) {
            throw new ArgumentException("PLCSIM is not supported by this authenticator");
        }
        return BlobMetadata.Write(blob, publicKey, key2, family);
    }

    internal int WriteSeed(byte[] blob, int offset, byte[] publicKey) {
        BigInteger preSeed = Seed.PreSeed(key1);
        Seed.Write(blob, offset, publicKey, preSeed, random);
        Seed.BlobKeys keys = Seed.DeriveKeys(preSeed);
        challengeKey = keys.ChallengeKey;
        checksumKey = keys.ChecksumKey;
        hashKey = keys.HashKey;
        checksum = Checksum.Multiply(Bytes.Le(iv), hashKey);
        return Seed.LENGTH;
    }

    internal int EncryptFullBlocks(byte[] blob, int offset, byte[] challenge) {
        int start = offset;
        Array.Copy(iv, 0, blob, offset, 16);
        offset += 16;
        byte[] block = Bytes.Xor(Bytes.AesEcb(challengeKey, iv), J.CopyOfRange(challenge, 2, 18), 16);
        offset = Emit(blob, offset, block);
        for (int i = 0; i < key2.Length / 16; i++) {
            block = Bytes.Xor(Bytes.AesEcb(challengeKey, iv), J.CopyOfRange(key2, 16 * i, 16 * i + 16), 16);
            offset = Emit(blob, offset, block);
        }
        return offset - start;
    }

    private int Emit(byte[] blob, int offset, byte[] block) {
        Array.Copy(block, 0, blob, offset, 16);
        encryptedBytes += 16;
        AdvanceCounter();
        UpdateChecksum(block);
        return offset + 16;
    }

    internal int EncryptFinalBlock(byte[] blob, int offset) {
        int leftover = Key2LeftoverLength();
        int leftoverStart = key2.Length - leftover;
        byte[] keystream = Bytes.AesEcb(challengeKey, iv);
        byte[] padded = new byte[16];
        for (int i = 0; i < leftover; i++) {
            padded[i] = (byte) (keystream[i] ^ key2[leftoverStart + i]);
        }
        Array.Copy(padded, 0, blob, offset, leftover);
        encryptedBytes += leftover;
        UpdateChecksum(padded);
        BigInteger finalChecksum = Checksum.Multiply(checksum.Xor(BigInteger.ValueOf(encryptedBytes).ShiftLeft(96)), hashKey);
        byte[] encrypted = Bytes.AesEcb(checksumKey, Bytes.ToLe(finalChecksum, 16));
        Array.Copy(encrypted, 0, blob, offset + leftover, 16);
        return leftover + 16;
    }

    private void AdvanceCounter() {
        BigInteger value = Bytes.Le(iv);
        BigInteger next = value.ShiftRight(1);
        if (value.TestBit(0)) {
            next = next.Xor(R);
        }
        iv = Bytes.ToLe(next, 16);
    }

    private void UpdateChecksum(byte[] block) {
        checksum = Checksum.Multiply(checksum.Xor(Bytes.Le(block, 0, 16)), hashKey);
    }
}
