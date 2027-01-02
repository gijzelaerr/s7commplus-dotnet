using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>
/// An attribute or member value: a scalar PValue, a fixed-size array, an array of BLOBs or a
/// sparse array of BLOBs or WSTRINGs (s7commplus-lean <c>Tree.lean</c>).
/// </summary>
internal interface Value {
    /// <summary>The value's datatype byte.</summary>
    int Datatype { get; }

    /// <summary>The value on the wire, flags byte first.</summary>
    byte[] Encode();

    /// <summary>The value's bytes as s7commplus <c>decode_pvalue_to_bytes</c> returns them.</summary>
    byte[] RawBytes();

    /// <summary>A scalar value.</summary>
    internal sealed record Scalar(PValue Value) : Value {
        public int Datatype { get {
            return Value.Datatype;
        } }

        public byte[] Encode() {
            return Value.Encode();
        }

        public byte[] RawBytes() {
            return Value.RawBytes();
        }
    }

    /// <summary>Flags <c>0x10</c>, <c>0x20</c> or <c>0x90</c>: a count and fixed-size elements, kept as their bytes.</summary>
    internal sealed record Array(int Datatype, byte[] Elements) : Value {

        public int Count() {
            return Elements.Length / DataType.ArrayElementSize(Datatype);
        }

        public byte[] Encode() {
            return new ByteWriter().U8(0x10).U8(Datatype).VlqU32(Count()).Bytes(Elements).ToByteArray();
        }

        public byte[] RawBytes() {
            return Elements.ToArray();
        }

        public bool Equals(Array? other) {
            return other is not null && other.Datatype == Datatype && J.ArrayEquals(other.Elements, Elements);
        }

        public override int GetHashCode() {
            return 31 * Datatype + J.ArrayHashCode(Elements);
        }
    }

    /// <summary>Flags <c>0x10</c>, datatype BLOB: a count and that many BLOB bodies.</summary>
    internal sealed record BlobArray(List<PValue> Values) : Value {

        public int Datatype { get {
            return DataType.BLOB;
        } }

        public byte[] Encode() {
            ByteWriter output = new ByteWriter().U8(0x10).U8(DataType.BLOB).VlqU32(Values.Size());
            foreach (PValue value in Values) {
                output.Bytes(value.EncodeBody());
            }
            return output.ToByteArray();
        }

        public byte[] RawBytes() {
            ByteWriter output = new ByteWriter();
            foreach (PValue value in Values) {
                output.Bytes(value.RawBytes());
            }
            return output.ToByteArray();
        }
    }

    /// <summary>One entry of a sparse array.</summary>
    internal sealed record Entry(long Key, PValue Value) {}

    /// <summary>Flags <c>0x40</c>: entries of a nonzero key and a value body, closed by key 0.</summary>
    internal sealed record Sparse(int Datatype, List<Entry> Entries) : Value {

        public byte[] Encode() {
            ByteWriter output = new ByteWriter().U8(0x40).U8(Datatype);
            foreach (Entry entry in Entries) {
                output.VlqU32(entry.Key).Bytes(entry.Value.EncodeBody());
            }
            return output.VlqU32(0).ToByteArray();
        }

        public byte[] RawBytes() {
            ByteWriter output = new ByteWriter();
            foreach (Entry entry in Entries) {
                output.Bytes(entry.Value.RawBytes());
            }
            return output.ToByteArray();
        }
    }

    /// <summary>
    /// Decodes a scalar value (flags <c>0x00</c> or <c>0x80</c>), a fixed-size array or an array
    /// of BLOBs (flags <c>0x10</c>, <c>0x20</c> or <c>0x90</c>), or a sparse array of BLOBs or WSTRINGs (flags
    /// <c>0x40</c>).
    /// </summary>
    public static Value Decode(ByteReader input) {
        int flags = input.Peek();
        if (flags == 0x10 || flags == 0x20 || flags == 0x90) { // 0x20: an S7-1500 sends its project languages so
            input.U8();
            int datatype = input.U8();
            if (datatype == DataType.BLOB) {
                long blobCount = input.VlqU32();
                List<PValue> values = new();
                for (long i = 0; i < blobCount; i++) {
                    values.Add(PValue.DecodeBlobBody(input));
                }
                return new BlobArray(values);
            }
            int size = DataType.ArrayElementSize(datatype);
            if (size == 0) {
                throw DecodeException.Invalid("unsupported array element datatype " + datatype);
            }
            long count = input.VlqU32();
            return new Array(datatype, input.Bytes(count * size));
        }
        if (flags == 0x40) {
            input.U8();
            int datatype = input.U8();
            if (datatype != DataType.BLOB && datatype != DataType.WSTRING) {
                throw DecodeException.Invalid("unsupported sparse array datatype " + datatype);
            }
            List<Entry> entries = new();
            while (true) {
                long key = input.VlqU32();
                if (key == 0) {
                    return new Sparse(datatype, entries);
                }
                entries.Add(new Entry(key, PValue.DecodeBody(datatype, input)));
            }
        }
        return new Scalar(PValue.Decode(input));
    }
}
