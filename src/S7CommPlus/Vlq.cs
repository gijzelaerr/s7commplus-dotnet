using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;

/// <summary>
/// Variable-length quantities of S7CommPlus.
///
/// The rules follow s7commplus-lean (<c>LeanS7CommPlus/Vlq.lean</c>, <c>VlqSigned.lean</c>):
/// seven-bit groups, most significant first, the high bit marking a continuation. 32-bit values
/// take at most five groups. 64-bit values take at most eight groups and then, when all eight
/// continue, a ninth byte carrying eight bits. Signed values are the two's-complement pattern
/// over the groups read, or over 64 bits for the nine-byte form.
///
/// <c>DecodeUInt32</c> returns a <c>long</c> and <c>DecodeUInt64</c> the 64-bit pattern as a <c>long</c>: cast it to <c>ulong</c> to read it unsigned.
/// </summary>
internal static class Vlq {

    /// <summary>A decoded value and the number of bytes it took.</summary>
    public sealed record Decoded(long Value, int Consumed) {}

    private static Decoded ReadGroups(byte[] data, int offset, int end, int limit) {
        long accumulator = 0;
        for (int index = 0; index < limit; index++) {
            if (offset + index >= end) {
                throw new DecodeException(DecodeError.Truncated);
            }
            int b = data[offset + index] & 0xff;
            accumulator = accumulator * 128 + (b & 0x7f);
            if (b < 0x80) {
                return new Decoded(accumulator, index + 1);
            }
        }
        throw new DecodeException(DecodeError.TooLong);
    }

    private static Decoded ReadGroupsThenByte(byte[] data, int offset, int end) {
        long accumulator = 0;
        for (int index = 0; index < 8; index++) {
            if (offset + index >= end) {
                throw new DecodeException(DecodeError.Truncated);
            }
            int b = data[offset + index] & 0xff;
            accumulator = accumulator * 128 + (b & 0x7f);
            if (b < 0x80) {
                return new Decoded(accumulator, index + 1);
            }
        }
        if (offset + 8 >= end) {
            throw new DecodeException(DecodeError.Truncated);
        }
        // accumulator < 2^56: the result is the 64-bit pattern, possibly negative as a long.
        return new Decoded((accumulator << 8) | data[offset + 8], 9);
    }

    private static long SignedOverGroups(long raw, int groups) {
        long width = 1L << (7 * groups); // at most 2^56
        return 2 * raw >= width ? raw - width : raw;
    }

    /// <summary>Decodes an unsigned 32-bit VLQ at <c>offset</c>; the value is 0 to 2^32 - 1.</summary>
    public static Decoded DecodeUInt32(byte[] data, int offset) {
        return DecodeUInt32(data, offset, data.Length);
    }

    /// <summary>As <c>DecodeUInt32(data, offset)</c>, reading no further than <c>end</c>.</summary>
    public static Decoded DecodeUInt32(byte[] data, int offset, int end) {
        Decoded raw = ReadGroups(data, offset, end, 5);
        if (raw.Value > 0xffffffffL) {
            throw new DecodeException(DecodeError.Range);
        }
        return raw;
    }

    /// <summary>Decodes an unsigned 64-bit VLQ at <c>offset</c>; the value is the unsigned 64-bit pattern.</summary>
    public static Decoded DecodeUInt64(byte[] data, int offset) {
        return DecodeUInt64(data, offset, data.Length);
    }

    /// <summary>As <c>DecodeUInt64(data, offset)</c>, reading no further than <c>end</c>.</summary>
    public static Decoded DecodeUInt64(byte[] data, int offset, int end) {
        return ReadGroupsThenByte(data, offset, end);
    }

    /// <summary>Decodes a signed 32-bit VLQ at <c>offset</c>.</summary>
    public static Decoded DecodeInt32(byte[] data, int offset) {
        return DecodeInt32(data, offset, data.Length);
    }

    /// <summary>As <c>DecodeInt32(data, offset)</c>, reading no further than <c>end</c>.</summary>
    public static Decoded DecodeInt32(byte[] data, int offset, int end) {
        Decoded raw = ReadGroups(data, offset, end, 5);
        long value = SignedOverGroups(raw.Value, raw.Consumed);
        if (value < int.MinValue || value > int.MaxValue) {
            throw new DecodeException(DecodeError.Range);
        }
        return new Decoded(value, raw.Consumed);
    }

    /// <summary>Decodes a signed 64-bit VLQ at <c>offset</c>.</summary>
    public static Decoded DecodeInt64(byte[] data, int offset) {
        return DecodeInt64(data, offset, data.Length);
    }

    /// <summary>As <c>DecodeInt64(data, offset)</c>, reading no further than <c>end</c>.</summary>
    public static Decoded DecodeInt64(byte[] data, int offset, int end) {
        Decoded raw = ReadGroupsThenByte(data, offset, end);
        if (raw.Consumed == 9) {
            return raw;
        }
        return new Decoded(SignedOverGroups(raw.Value, raw.Consumed), raw.Consumed);
    }

    private static byte[] Groups(long value, int count, bool lastFull) {
        // count groups of value (arithmetic shift keeps negative patterns), the last one
        // without the continuation bit; lastFull: eight groups of value >>> 8 then the low byte.
        if (lastFull) {
            byte[] full = new byte[9];
            long high = value >>> 8;
            for (int i = 7; i >= 0; i--) {
                full[i] = (byte) ((high & 0x7f) | 0x80);
                high >>>= 7;
            }
            full[8] = (byte) value;
            return full;
        }
        byte[] output = new byte[count];
        long v = value;
        output[count - 1] = (byte) (v & 0x7f);
        for (int i = count - 2; i >= 0; i--) {
            v >>= 7;
            output[i] = (byte) ((v & 0x7f) | 0x80);
        }
        return output;
    }

    /// <summary>The shortest VLQ of an unsigned 32-bit value (0 to 2^32 - 1).</summary>
    public static byte[] EncodeUInt32(long value) {
        if (value < 0 || value > 0xffffffffL) {
            throw new ArgumentException("Value out of range for uint32 VLQ: " + value);
        }
        int count = 1;
        while (count < 5 && value >= (1L << (7 * count))) {
            count++;
        }
        return Groups(value, count, false);
    }

    /// <summary>The shortest VLQ of an unsigned 64-bit value, given as its 64-bit pattern.</summary>
    public static byte[] EncodeUInt64(long value) {
        if (value < 0 || value >= (1L << 56)) {
            return Groups(value, 9, true);
        }
        int count = 1;
        while (value >= (1L << (7 * count))) {
            count++;
        }
        return Groups(value, count, false);
    }

    /// <summary>The shortest VLQ of a signed 32-bit value.</summary>
    public static byte[] EncodeInt32(int value) {
        return EncodeSigned(value, 5);
    }

    /// <summary>The shortest VLQ of a signed 64-bit value.</summary>
    public static byte[] EncodeInt64(long value) {
        if (value < -(1L << 55) || value >= (1L << 55)) {
            return Groups(value, 9, true);
        }
        return EncodeSigned(value, 8);
    }

    private static byte[] EncodeSigned(long value, int max) {
        int count = 1;
        while (count < max) {
            long bound = 1L << (7 * count - 1); // 64 * 128^(count-1)
            if (value >= -bound && value < bound) {
                break;
            }
            count++;
        }
        return Groups(value, count, false);
    }
}
