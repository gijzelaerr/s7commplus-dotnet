using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>Big-endian and VLQ output.</summary>
internal sealed class ByteWriter {
    private readonly MemoryStream output = new MemoryStream();

    /// <summary>An empty writer.</summary>
    public ByteWriter() {
    }

    /// <summary>Writes a byte.</summary>
    public ByteWriter U8(int value) {
        output.WriteByte((byte) (value & 0xff));
        return this;
    }

    /// <summary>Writes a big-endian 16-bit integer.</summary>
    public ByteWriter U16(int value) {
        output.WriteByte((byte) ((value >>> 8) & 0xff));
        output.WriteByte((byte) (value & 0xff));
        return this;
    }

    /// <summary>Writes a big-endian 32-bit integer.</summary>
    public ByteWriter U32(long value) {
        for (int shift = 24; shift >= 0; shift -= 8) {
            output.WriteByte((byte) ((int) (value >>> shift) & 0xff));
        }
        return this;
    }

    /// <summary>Writes a big-endian 64-bit integer.</summary>
    public ByteWriter U64(long value) {
        for (int shift = 56; shift >= 0; shift -= 8) {
            output.WriteByte((byte) ((int) (value >>> shift) & 0xff));
        }
        return this;
    }

    /// <summary>Writes bytes.</summary>
    public ByteWriter Bytes(byte[] data) {
        output.Write(data, 0, data.Length);
        return this;
    }

    /// <summary>Writes the low byte of each value.</summary>
    public ByteWriter Bytes(params int[] values) {
        foreach (int value in values) {
            output.WriteByte((byte) (value & 0xff));
        }
        return this;
    }

    /// <summary>Writes an unsigned 32-bit VLQ.</summary>
    public ByteWriter VlqU32(long value) {
        return Bytes(Vlq.EncodeUInt32(value));
    }

    /// <summary>Writes an unsigned 64-bit VLQ.</summary>
    public ByteWriter VlqU64(long value) {
        return Bytes(Vlq.EncodeUInt64(value));
    }

    /// <summary>Writes a signed 32-bit VLQ.</summary>
    public ByteWriter VlqI32(int value) {
        return Bytes(Vlq.EncodeInt32(value));
    }

    /// <summary>Writes a signed 64-bit VLQ.</summary>
    public ByteWriter VlqI64(long value) {
        return Bytes(Vlq.EncodeInt64(value));
    }

    /// <summary>The number of bytes written.</summary>
    public int Size { get {
        return (int) output.Length;
    } }

    /// <summary>The bytes written.</summary>
    public byte[] ToByteArray() {
        return output.ToArray();
    }

    /// <summary><c>data</c> as lower-case hex.</summary>
    public static string Hex(byte[] data) {
        StringBuilder text = new StringBuilder(data.Length * 2);
        foreach (byte b in data) {
            text.Append(J.ForDigit((b >> 4) & 0xf, 16)).Append(J.ForDigit(b & 0xf, 16));
        }
        return text.ToString();
    }

    /// <summary>Lower- or upper-case hex as bytes, or null when it is not hex.</summary>
    public static byte[] Unhex(string text) {
        if (text.Length % 2 != 0) {
            return null;
        }
        byte[] data = new byte[text.Length / 2];
        for (int i = 0; i < data.Length; i++) {
            int high = J.Digit(text[2 * i], 16);
            int low = J.Digit(text[2 * i + 1], 16);
            if (high < 0 || low < 0) {
                return null;
            }
            data[i] = (byte) (high * 16 + low);
        }
        return data;
    }

    /// <summary>The concatenation of byte arrays.</summary>
    public static byte[] Concat(params byte[][] parts) {
        ByteWriter writer = new ByteWriter();
        foreach (byte[] part in parts) {
            writer.Bytes(part);
        }
        return writer.ToByteArray();
    }
}
