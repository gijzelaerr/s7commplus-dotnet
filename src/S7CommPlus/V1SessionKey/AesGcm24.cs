using BigInteger = Org.BouncyCastle.Math.BigInteger;
using System.Text;

namespace S7CommPlus.V1SessionKey;


/// <summary>
/// AES-GCM as the PLCSIM blob uses it: a 16-byte IV hashed into J0, and a 24-bit counter in the
/// last three bytes (s7commplus <c>aes_gcm.py</c>).
/// </summary>
sealed class AesGcm24 {
    private static readonly BigInteger R = BigInteger.ValueOf(225).ShiftLeft(120);
    private readonly byte[] key;
    private BigInteger h;
    private byte[] j0 = new byte[16];
    private readonly byte[] counter = new byte[16];
    private byte[] keystream = new byte[16];
    private readonly byte[] ghash = new byte[16];
    private long length;

    internal AesGcm24(byte[] key) {
        if (key.Length != 16) {
            throw new ArgumentException("key must be 16 bytes");
        }
        this.key = key.ToArray();
    }

    /// <summary>X·H in GCM's bit order.</summary>
    internal static byte[] Multiply(byte[] x, BigInteger h) {
        BigInteger a = new BigInteger(1, x);
        BigInteger b = h;
        BigInteger product = BigInteger.Zero;
        for (int bit = 127; bit >= 0; bit--) {
            if (a.TestBit(bit)) {
                product = product.Xor(b);
            }
            BigInteger shifted = b.ShiftRight(1);
            b = b.TestBit(0) ? shifted.Xor(R) : shifted;
        }
        return Bytes.ToBe(product, 16);
    }

    private void GhashBlock() {
        Array.Copy(Multiply(ghash, h), 0, ghash, 0, 16);
    }

    private void Fold(byte[] block, int offset) {
        for (int i = 0; i < 16; i++) {
            ghash[i] ^= block[offset + i];
        }
        GhashBlock();
    }

    internal void Start(byte[] iv) {
        if (iv.Length == 0 || iv.Length % 16 != 0) {
            throw new ArgumentException("only IVs of a multiple of 16 bytes are implemented");
        }
        h = new BigInteger(1, Bytes.AesEcb(key, new byte[16]));
        Array.Fill(ghash, (byte) 0);
        for (int offset = 0; offset < iv.Length; offset += 16) {
            Fold(iv, offset);
        }
        Fold(Bytes.ToBe(BigInteger.ValueOf(8L * iv.Length), 16), 0);
        j0 = ghash.ToArray();
        Array.Copy(j0, 0, counter, 0, 16);
        Array.Fill(ghash, (byte) 0);
        length = 0;
    }

    private void IncrementCounter() {
        int value = (((counter[13] & 0xff) << 16) | ((counter[14] & 0xff) << 8) | (counter[15] & 0xff)) + 1;
        counter[13] = (byte) (value >> 16);
        counter[14] = (byte) (value >> 8);
        counter[15] = (byte) value;
    }

    internal byte[] Encrypt(byte[] plaintext) {
        byte[] output = new byte[plaintext.Length];
        for (int i = 0; i < plaintext.Length; i++) {
            int position = (int) (length % 16);
            if (position == 0) {
                IncrementCounter();
                keystream = Bytes.AesEcb(key, counter);
            }
            output[i] = (byte) (plaintext[i] ^ keystream[position]);
            ghash[position] ^= output[i];
            length++;
            if (position == 15) {
                GhashBlock();
            }
        }
        return output;
    }

    internal byte[] Tag() {
        if (length % 16 != 0) {
            GhashBlock();
        }
        Fold(Bytes.ToBe(BigInteger.ValueOf(8L * length), 16), 0);
        return Bytes.Xor(ghash, Bytes.AesEcb(key, j0), 16);
    }
}
