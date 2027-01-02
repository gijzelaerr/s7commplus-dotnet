using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>
/// A scalar typed value: the datatype and its value, as s7commplus-lean <c>PValue.lean</c>
/// models it. Fixed-width and VLQ integers are kept as their bit pattern in <c>.Bits()</c>;
/// BLOB and WSTRING keep their bytes in <c>.Data</c> (WSTRING as UTF-8, unchecked). A BLOB
/// with root id 2 or more is type-safe and carries an eight-byte header and flags.
/// </summary>
internal sealed class PValue {
    private readonly int datatype;
    private readonly long bits;
    private readonly byte[] data;
    private readonly long blobRoot;
    private readonly long blobHeader;
    private readonly long blobFlags;

    private PValue(int datatype, long bits, byte[] data, long blobRoot, long blobHeader, long blobFlags) {
        this.datatype = datatype;
        this.bits = bits;
        this.data = data;
        this.blobRoot = blobRoot;
        this.blobHeader = blobHeader;
        this.blobFlags = blobFlags;
    }

    /// <summary>A value of a non-BLOB, non-WSTRING datatype with the given bit pattern.</summary>
    public static PValue Of(int datatype, long bits) {
        if (datatype == DataType.BLOB || datatype == DataType.WSTRING) {
            throw new ArgumentException("use Blob() or Wstring()");
        }
        return new PValue(datatype, bits, new byte[0], 0, 0, 0);
    }

    public static PValue NullValue() {
        return Of(DataType.NULL, 0);
    }

    public static PValue Udint(long value) {
        return Of(DataType.UDINT, value);
    }

    public static PValue Rid(long value) {
        return Of(DataType.RID, value);
    }

    public static PValue Usint(int value) {
        return Of(DataType.USINT, value & 0xff);
    }

    public static PValue Blob(long root, byte[] data) {
        if (root > 1) {
            throw new ArgumentException("root id 2 or more needs TypedBlob()");
        }
        return new PValue(DataType.BLOB, 0, data.ToArray(), root, 0, 0);
    }

    public static PValue TypedBlob(long root, long header, long flags, byte[] data) {
        return new PValue(DataType.BLOB, 0, data.ToArray(), root, header, flags);
    }

    public static PValue Wstring(byte[] utf8) {
        return new PValue(DataType.WSTRING, 0, utf8.ToArray(), 0, 0, 0);
    }

    public static PValue Wstring(string text) {
        return Wstring(Encoding.UTF8.GetBytes(text));
    }

    public int Datatype { get {
        return datatype;
    } }

    /// <summary>The value's bit pattern: unsigned for unsigned types, sign-extended for DINT and LINT.</summary>
    public long Bits() {
        return bits;
    }

    public byte[] Data { get {
        return data.ToArray();
    } }

    public long BlobRoot() {
        return blobRoot;
    }

    public long BlobHeader() {
        return blobHeader;
    }

    public long BlobFlags() {
        return blobFlags;
    }

    public bool IsTypedBlob() {
        return datatype == DataType.BLOB && blobRoot > 1;
    }

    private static void EncodeBytes(ByteWriter output, byte[] data) {
        output.VlqU32(data.Length).Bytes(data);
    }

    /// <summary>The value bytes after the flags and datatype bytes.</summary>
    public byte[] EncodeBody() {
        ByteWriter output = new ByteWriter();
        switch (datatype) {
            case DataType.NULL:
                break;
            case DataType.BOOL: case DataType.USINT: case DataType.SINT: case DataType.BYTE:
                output.U8((int) bits);
                break;
            case DataType.UINT: case DataType.INT: case DataType.WORD:
                output.U16((int) bits);
                break;
            case DataType.UDINT: case DataType.AID:
                output.VlqU32(bits & 0xffffffffL);
                break;
            case DataType.ULINT:
                output.VlqU64(bits);
                break;
            case DataType.DINT:
                output.VlqI32((int) bits);
                break;
            case DataType.LINT: case DataType.TIMESPAN:
                output.VlqI64(bits);
                break;
            case DataType.DWORD: case DataType.REAL: case DataType.RID:
                output.U32(bits);
                break;
            case DataType.LWORD: case DataType.LREAL: case DataType.TIMESTAMP:
                output.U64(bits);
                break;
            case DataType.BLOB:
                output.VlqU32(blobRoot);
                if (blobRoot > 1) {
                    output.U64(blobHeader).VlqU32(blobFlags);
                    if (blobFlags == 0) { // members, ended by key 0
                        output.Bytes(data).U8(0);
                        break;
                    }
                }
                EncodeBytes(output, data);
                break;
            case DataType.WSTRING:
                EncodeBytes(output, data);
                break;
            default:
                throw new InvalidOperationException("datatype " + datatype);
        }
        return output.ToByteArray();
    }

    /// <summary>The scalar PValue: flags <c>0x00</c>, the datatype byte and the value bytes.</summary>
    public byte[] Encode() {
        return ByteWriter.Concat(new byte[] {0x00, (byte) datatype}, EncodeBody());
    }

    /// <summary>
    /// The value's big-endian bytes, as s7commplus <c>decode_pvalue_to_bytes</c> returns them:
    /// fixed-width values in their width, VLQ values widened to 4 or 8 bytes, a BLOB's or
    /// WSTRING's data.
    /// </summary>
    public byte[] RawBytes() {
        ByteWriter output = new ByteWriter();
        switch (datatype) {
            case DataType.NULL:
                break;
            case DataType.BOOL: case DataType.USINT: case DataType.SINT: case DataType.BYTE:
                output.U8((int) bits);
                break;
            case DataType.UINT: case DataType.INT: case DataType.WORD:
                output.U16((int) bits);
                break;
            case DataType.UDINT: case DataType.AID: case DataType.DINT: case DataType.DWORD:
            case DataType.REAL: case DataType.RID:
                output.U32(bits);
                break;
            case DataType.ULINT: case DataType.LINT: case DataType.LWORD: case DataType.LREAL:
            case DataType.TIMESTAMP: case DataType.TIMESPAN:
                output.U64(bits);
                break;
            default:
                output.Bytes(data);
                break;
        }
        return output.ToByteArray();
    }

    internal static byte[] DecodeBytes(ByteReader input) {
        long length = input.VlqU32();
        return input.Bytes(length);
    }

    internal static bool TypedBlobFlags(long flags) {
        return flags == 0x02 || flags == 0x03 || flags == 0x83;
    }

    /// <summary>
    /// What a type-safe BLOB with flags 0 holds instead of a length and bytes: members, each a key and a plain BLOB, up to
    /// the key 0. They are returned as sent, without that key. Attribute 7921 of the CPU object of a CPU 1211C FW V4.7, a
    /// CPU 1511-1 PN FW V2.9.9 and a CPU 1512SP F-1 PN FW V4.1.6 is such a BLOB.
    /// </summary>
    private static byte[] DecodeBlobMembers(ByteReader input) {
        ByteWriter members = new();
        while (input.VlqU32() is var key && key != 0) {
            if (input.U16() != DataType.BLOB || input.VlqU32() is var root && root > 1) {
                throw DecodeException.Invalid("unsupported member of a type-safe BLOB");
            }
            members.VlqU32(key).U8(0).U8(DataType.BLOB).VlqU32(root);
            EncodeBytes(members, DecodeBytes(input));
        }
        return members.ToByteArray();
    }

    /// <summary>A BLOB after its datatype byte.</summary>
    internal static PValue DecodeBlobBody(ByteReader input) {
        long root = input.VlqU32();
        if (root <= 1) {
            return new PValue(DataType.BLOB, 0, DecodeBytes(input), root, 0, 0);
        }
        long header = input.U64();
        long flags = input.VlqU32();
        if (flags == 0) {
            return new PValue(DataType.BLOB, 0, DecodeBlobMembers(input), root, header, flags);
        }
        if (!TypedBlobFlags(flags)) {
            throw DecodeException.Invalid("unsupported type-safe BLOB flags " + flags);
        }
        return new PValue(DataType.BLOB, 0, DecodeBytes(input), root, header, flags);
    }

    /// <summary>The value bytes of <c>datatype</c>, after the flags and datatype bytes.</summary>
    internal static PValue DecodeBody(int datatype, ByteReader input) {
        switch (datatype) {
            case DataType.NULL:
                return NullValue();
            case DataType.BOOL: case DataType.USINT: case DataType.SINT: case DataType.BYTE:
                return Of(datatype, input.U8());
            case DataType.UINT: case DataType.INT: case DataType.WORD:
                return Of(datatype, input.U16());
            case DataType.UDINT: case DataType.AID:
                return Of(datatype, input.VlqU32());
            case DataType.ULINT:
                return Of(datatype, input.VlqU64());
            case DataType.DINT:
                return Of(datatype, input.VlqI32());
            case DataType.LINT: case DataType.TIMESPAN:
                return Of(datatype, input.VlqI64());
            case DataType.DWORD: case DataType.REAL: case DataType.RID:
                return Of(datatype, input.U32());
            case DataType.LWORD: case DataType.LREAL: case DataType.TIMESTAMP:
                return Of(datatype, input.U64());
            case DataType.BLOB:
                return DecodeBlobBody(input);
            case DataType.WSTRING:
                return Wstring(DecodeBytes(input));
            default:
                throw DecodeException.Invalid("unsupported PValue datatype " + datatype);
        }
    }

    /// <summary>
    /// Decodes a scalar PValue. The flags byte is <c>0x00</c>, or <c>0x80</c>, which a CPU
    /// 1512SP F-1 PN FW V1.8.4 sets on every value of a read reply.
    /// </summary>
    public static PValue Decode(ByteReader input) {
        int flags = input.U8();
        if (flags != 0x00 && flags != 0x80) {
            throw DecodeException.Invalid("unsupported PValue flags " + flags);
        }
        return DecodeBody(input.U8(), input);
    }

    public override bool Equals(object? other) {
        if (!(other is PValue)) {
            return false;
        }
        PValue o = (PValue) other;
        return datatype == o.datatype && bits == o.bits && J.ArrayEquals(data, o.data) && blobRoot == o.blobRoot
                && blobHeader == o.blobHeader && blobFlags == o.blobFlags;
    }

    public override int GetHashCode() {
        return HashCode.Combine(datatype, bits, J.ArrayHashCode(data), blobRoot);
    }

    public override string ToString() {
        return "PValue(" + datatype + ", " + (data.Length > 0 ? ByteWriter.Hex(data) : J.LongToString(bits)) + ")";
    }
}
