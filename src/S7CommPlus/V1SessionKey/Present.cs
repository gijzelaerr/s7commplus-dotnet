using BigInteger = Org.BouncyCastle.Math.BigInteger;
using System.Text;

namespace S7CommPlus.V1SessionKey;


/// <summary>
/// The PRESENT-80 variant of the real-PLC blob (s7commplus <c>real_plc/present.py</c>, recovered
/// from HarpoS7's Family 0 code). Blocks are 64-bit, keys 80-bit; byte order as there.
/// </summary>
static class Present {
    private static readonly BigInteger KEY_OFFSET = new BigInteger("641256765409215788694990");
    private const long FIRST_ROUND_KEY_OFFSET = 8864812498944L;
    private static readonly BigInteger VALUE_MASK = BigInteger.One.ShiftLeft(160).Subtract(BigInteger.One);
    private static readonly BigInteger KEY_MASK = BigInteger.One.ShiftLeft(80).Subtract(BigInteger.One);
    private static readonly BigInteger LOW76 = BigInteger.One.ShiftLeft(76).Subtract(BigInteger.One);
    private static readonly int[] SBOX = {12, 5, 6, 11, 9, 0, 10, 13, 3, 14, 15, 8, 4, 7, 1, 2};
    private static readonly long[][] SP = J.NewArray<long>(8, 256);

    static Present() {
        for (int b = 0; b < 8; b++) {
            for (int value = 0; value < 256; value++) {
                int substituted = (SBOX[value >> 4] << 4) | SBOX[value & 15];
                long output = 0;
                for (int bit = 0; bit < 8; bit++) {
                    if (((substituted >> bit) & 1) != 0) {
                        int from = 8 * b + bit;
                        int to = from == 63 ? 63 : (16 * from) % 63;
                        output |= 1L << to;
                    }
                }
                SP[b][value] = output;
            }
        }
    }


    private static BigInteger Update(BigInteger register, int counter) {
        register = register.ShiftLeft(61).Or(register.ShiftRight(19)).And(KEY_MASK);
        BigInteger top = BigInteger.ValueOf(SBOX[register.ShiftRight(76).IntValue]).ShiftLeft(76);
        return top.Or(register.And(LOW76)).Xor(BigInteger.ValueOf(counter).ShiftLeft(15));
    }

    internal static long[] RoundKeys(BigInteger key) {
        long[] keys = new long[32];
        keys[0] = key.ShiftRight(16).LongValue ^ FIRST_ROUND_KEY_OFFSET;
        BigInteger register = Update(key.Xor(KEY_OFFSET), 1);
        for (int counter = 1; counter < 32; counter++) {
            keys[counter] = register.ShiftRight(16).LongValue;
            register = Update(register, counter + 1);
            if (counter == 1) {
                register = register.Xor(BigInteger.ValueOf(64));
            }
        }
        return keys;
    }

    internal static long Rounds(long state, long[] keys) {
        for (int i = 0; i < keys.Length - 1; i++) {
            state ^= keys[i];
            long next = 0;
            for (int b = 0; b < 8; b++) {
                next |= SP[b][(int) ((state >>> (8 * b)) & 0xff)];
            }
            state = next;
        }
        return state ^ keys[keys.Length - 1];
    }

    internal static long Encrypt(long block, BigInteger key) {
        return System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(Rounds(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(block), RoundKeys(key)));
    }

    /// <summary><c>int.from_bytes(half.to_bytes(10, "little"), "big")</c>: the 80-bit value byte-reversed.</summary>
    internal static BigInteger KeyRegister(BigInteger half) {
        byte[] le = Bytes.ToLe(half, 10);
        return new BigInteger(1, le);
    }

    internal static BigInteger[] KeyHalves(BigInteger value) {
        return new BigInteger[] {KeyRegister(value.And(KEY_MASK)), KeyRegister(value.ShiftRight(80))};
    }

    /// <summary>Encrypts up to three blocks under their keys and packs the results little-endian into 160 bits.</summary>
    internal static BigInteger EncryptBlocks(long[] blocks, BigInteger[] keys) {
        BigInteger sum = BigInteger.Zero;
        for (int i = 0; i < blocks.Length; i++) {
            sum = sum.Add(Bytes.Unsigned(Encrypt(blocks[i], keys[i])).ShiftLeft(64 * i));
        }
        return sum.And(VALUE_MASK);
    }
}
