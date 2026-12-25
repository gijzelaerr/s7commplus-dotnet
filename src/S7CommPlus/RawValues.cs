using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>
/// Any PValue of a read reply as its raw big-endian bytes, as s7commplus
/// <c>codec.decode_pvalue_to_bytes</c> returns them: scalars in their width (VLQ integers
/// widened), BLOB and WSTRING data, the elements of fixed and dynamic arrays, the data of a sparse
/// BLOB or WSTRING array joined, the members of a struct joined, and a packed struct's bytes.
/// </summary>
internal static class RawValues {

    /// <summary>The bytes and how many input bytes they took.</summary>
    public sealed record Decoded(byte[] Bytes, int Consumed) {}

    private static bool PackedStruct(long id) {
        return (id > 0x90000000L && id < 0x9fffffffL) || (id > 0x02000000L && id < 0x02ffffffL);
    }

    internal static int ElementSize(int datatype) {
        switch (datatype) {
            case DataType.BOOL: case DataType.USINT: case DataType.BYTE: case DataType.SINT:
                return 1;
            case DataType.UINT: case DataType.WORD: case DataType.INT:
                return 2;
            case DataType.REAL: case DataType.DWORD: case DataType.RID:
                return 4;
            case DataType.LREAL: case DataType.TIMESTAMP: case DataType.LWORD:
                return 8;
            default:
                return 0;
        }
    }

    public static Decoded Decode(byte[] data, int offset) {
        ByteReader input = new ByteReader(data, offset, data.Length);
        byte[] bytes = Decode(input);
        return new Decoded(bytes, input.Offset - offset);
    }

    /// <summary>Deepest struct nesting decoded; a PLC cannot make the client run out of stack.</summary>
    private const int MAX_DEPTH = 64;

    internal static byte[] Decode(ByteReader input) {
        return Decode(input, 0);
    }

    private static byte[] Decode(ByteReader input, int depth) {
        if (depth > MAX_DEPTH) {
            throw DecodeException.Invalid("Structs nested deeper than " + MAX_DEPTH);
        }
        int flags = input.U8();
        int datatype = input.U8();
        int kind = flags & 0x70;
        ByteWriter output = new ByteWriter();
        if (kind == 0x40) {
            if (datatype != DataType.BLOB && datatype != DataType.WSTRING) {
                throw DecodeException.Invalid("Unsupported sparse array PValue datatype: " + datatype);
            }
            HashSet<long> keys = new();
            while (true) {
                long key = input.VlqU32();
                if (key == 0) {
                    return output.ToByteArray();
                }
                if (!keys.Add(key)) {
                    throw DecodeException.Invalid("Repeated sparse array key " + key);
                }
                output.Bytes(PValue.DecodeBody(datatype, input).Data);
            }
        }
        if (kind == 0x10 || kind == 0x20) {
            long count = input.VlqU32();
            if (datatype == DataType.BLOB) {
                for (long i = 0; i < count; i++) {
                    output.Bytes(PValue.DecodeBlobBody(input).Data);
                }
                return output.ToByteArray();
            }
            int size = ElementSize(datatype);
            if (size > 0) {
                return input.Bytes(count * size);
            }
            for (long i = 0; i < count; i++) {
                switch (datatype) {
                    case DataType.ULINT:
                        output.U64(input.VlqU64());
                        break;
                    case DataType.LINT: case DataType.TIMESPAN:
                        output.U64(input.VlqI64());
                        break;
                    case DataType.DINT:
                        output.U32(input.VlqI32());
                        break;
                    default:
                        output.U32(input.VlqU32());
                        break;
                }
            }
            return output.ToByteArray();
        }
        if (kind != 0) {
            throw DecodeException.Invalid("Invalid PValue flags: " + flags);
        }
        switch (datatype) {
            case DataType.S7STRING:
                return PValue.DecodeBytes(input);
            case DataType.STRUCT: {
                long id = input.U32();
                if (PackedStruct(id)) {
                    input.Skip(8);
                    long transport = input.VlqU32();
                    long count = input.VlqU32();
                    if ((transport & 0x400) != 0) {
                        count = input.VlqU32();
                    }
                    return input.Bytes(count);
                }
                long key = input.VlqU32();
                while (key > 0) {
                    output.Bytes(Decode(input, depth + 1));
                    key = input.VlqU32();
                }
                return output.ToByteArray();
            }
            default:
                return PValue.DecodeBody(datatype, input).RawBytes();
        }
    }
}
