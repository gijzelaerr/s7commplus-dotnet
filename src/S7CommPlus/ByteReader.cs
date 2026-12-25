using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>
/// A bounded cursor over bytes. Every read checks the bounds and throws <c>DecodeException</c>
/// instead of reading past the end, so decoders built on it never index out of range.
/// </summary>
internal sealed class ByteReader {
    private readonly byte[] data;
    private readonly int end;
    private int offset;

    /// <summary>A cursor over all of <c>data</c>.</summary>
    public ByteReader(byte[] data) : this(data, 0, data.Length) {
    }

    /// <summary>A cursor over <c>data[offset, end)</c>, starting at <c>offset</c>.</summary>
    public ByteReader(byte[] data, int offset, int end) {
        if (offset < 0 || end > data.Length || offset > end) {
            throw new ArgumentException("bad range");
        }
        this.data = data;
        this.offset = offset;
        this.end = end;
    }

    /// <summary>The position of the next read.</summary>
    public int Offset { get {
        return offset;
    } }

    /// <summary>Moves the position.</summary>
    public void Seek(int newOffset) {
        if (newOffset < 0 || newOffset > end) {
            throw new ArgumentException("bad offset");
        }
        offset = newOffset;
    }

    /// <summary>The bytes left before the end.</summary>
    public int Remaining() {
        return end - offset;
    }

    /// <summary>Whether no bytes are left.</summary>
    public bool AtEnd() {
        return offset >= end;
    }

    /// <summary>The underlying array.</summary>
    public byte[] Data { get {
        return data;
    } }

    private void Need(int count) {
        if (count < 0 || count > end - offset) {
            throw new DecodeException(DecodeError.Truncated);
        }
    }

    /// <summary>The next byte without consuming it, or -1 at the end.</summary>
    public int Peek() {
        return offset < end ? data[offset] & 0xff : -1;
    }

    /// <summary>Reads an unsigned byte.</summary>
    public int U8() {
        Need(1);
        return data[offset++] & 0xff;
    }

    /// <summary>Reads a big-endian unsigned 16-bit integer.</summary>
    public int U16() {
        Need(2);
        int value = ((data[offset] & 0xff) << 8) | (data[offset + 1] & 0xff);
        offset += 2;
        return value;
    }

    /// <summary>Reads a big-endian unsigned 32-bit integer.</summary>
    public long U32() {
        Need(4);
        long value = 0;
        for (int i = 0; i < 4; i++) {
            value = (value << 8) | data[offset + i];
        }
        offset += 4;
        return value;
    }

    /// <summary>Reads a big-endian 64-bit integer.</summary>
    public long U64() {
        Need(8);
        long value = 0;
        for (int i = 0; i < 8; i++) {
            value = (value << 8) | data[offset + i];
        }
        offset += 8;
        return value;
    }

    /// <summary>Reads <c>count</c> bytes.</summary>
    public byte[] Bytes(long count) {
        if (count > int.MaxValue) {
            throw new DecodeException(DecodeError.Truncated);
        }
        Need((int) count);
        byte[] result = J.CopyOfRange(data, offset, offset + (int) count);
        offset += (int) count;
        return result;
    }

    /// <summary>Skips <c>count</c> bytes.</summary>
    public void Skip(long count) {
        Bytes(count);
    }

    /// <summary>Reads an unsigned 32-bit VLQ.</summary>
    public long VlqU32() {
        Vlq.Decoded d = Vlq.DecodeUInt32(data, offset, end);
        offset += d.Consumed;
        return d.Value;
    }

    /// <summary>Reads an unsigned 64-bit VLQ.</summary>
    public long VlqU64() {
        Vlq.Decoded d = Vlq.DecodeUInt64(data, offset, end);
        offset += d.Consumed;
        return d.Value;
    }

    /// <summary>Reads a signed 32-bit VLQ.</summary>
    public int VlqI32() {
        Vlq.Decoded d = Vlq.DecodeInt32(data, offset, end);
        offset += d.Consumed;
        return (int) d.Value;
    }

    /// <summary>Reads a signed 64-bit VLQ.</summary>
    public long VlqI64() {
        Vlq.Decoded d = Vlq.DecodeInt64(data, offset, end);
        offset += d.Consumed;
        return d.Value;
    }

    /// <summary>The rest of the input.</summary>
    public byte[] Rest() {
        byte[] result = J.CopyOfRange(data, offset, end);
        offset = end;
        return result;
    }

    /// <summary>Fails unless every byte was read.</summary>
    public void Finish() {
        if (offset != end) {
            throw DecodeException.Invalid("trailing bytes at offset " + offset);
        }
    }
}
