using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>
/// The vartype (<c>0xAB</c>) and varname (<c>0xAC</c>) lists of a type object, as
/// s7commplus-lean <c>TypeInfo.lean</c> decodes them: blocks that each start with a big-endian
/// 16-bit length, closed by a block of length 0. The first block of a vartype list starts with a
/// 4-byte FirstId. An element must end exactly at its block's end.
/// </summary>
internal static class TypeInfo {

    /// <summary>The byte size of each POffsetInfoType, by the selector in bits 12-15 of the attribute flags.</summary>
    internal static int OffsetInfoSize(int kind) {
        switch (kind) {
            case 0: return 104;
            case 1: case 8: return 4;
            case 2: case 9: return 12;
            case 3: case 10: return 20;
            case 4: case 11: return 68;
            case 5: case 12: return 32;
            case 6: case 13: return 48;
            case 7: case 14: return 96;
            case 15: return 40;
            default: return 0;
        }
    }

    /// <summary>One vartype entry: a 12-byte header and the POffsetInfoType its flags select.</summary>
    public sealed record VartypeElement(byte[] Header, byte[] OffsetInfo) {
        private static long Le32(byte[] data, int index) {
            return (data[index] & 0xffL) | (data[index + 1] & 0xffL) << 8 | (data[index + 2] & 0xffL) << 16
                    | (data[index + 3] & 0xffL) << 24;
        }

        public long Lid { get {
            return Le32(Header, 0);
        } }

        public long SymbolCrc { get {
            return Le32(Header, 4);
        } }

        public int Softdatatype { get {
            return Header[8] & 0xff;
        } }

        public int AttributeFlags { get {
            return (Header[9] & 0xff) << 8 | (Header[10] & 0xff);
        } }

        public int BitOffsetFlags() {
            return Header[11] & 0xff;
        }

        /// <summary>The POffsetInfoType selector.</summary>
        public int Kind { get {
            return (Header[9] & 0xff) >>> 4;
        } }

        internal byte[] Encode() {
            return ByteWriter.Concat(Header, OffsetInfo);
        }

        internal static VartypeElement Decode(ByteReader input) {
            byte[] Header = input.Bytes(12);
            byte[] info = input.Bytes(OffsetInfoSize((Header[9] & 0xff) >>> 4));
            return new VartypeElement(Header, info);
        }
    }

    /// <summary>A blocked list: the first block's prefix and the elements of each block.</summary>
    public sealed record Blocked<T>(byte[] FirstPrefix, List<List<T>> Blocks) {
        public List<T> Elements { get {
            List<T> all = new();
            foreach (List<T> block in Blocks) {
                all.AddAll(block);
            }
            return all;
        } }

        internal byte[] Encode(Func<T, byte[]> encoder) {
            ByteWriter output = new ByteWriter();
            bool first = true;
            foreach (List<T> block in Blocks) {
                ByteWriter body = new ByteWriter();
                if (first) {
                    body.Bytes(FirstPrefix);
                    first = false;
                }
                foreach (T element in block) {
                    body.Bytes(encoder(element));
                }
                output.U16(body.Size).Bytes(body.ToByteArray());
            }
            return output.U16(0).ToByteArray();
        }

        private static List<T> UntilEnd(Func<ByteReader, T> decoder, byte[] body, int start) {
            ByteReader input = new ByteReader(body, start, body.Length);
            List<T> elements = new();
            while (!input.AtEnd()) {
                elements.Add(decoder(input));
            }
            return elements;
        }

        internal static Blocked<T> Decode(Func<ByteReader, T> decoder, int prefixSize, ByteReader input) {
            int length = input.U16();
            if (length == 0) {
                return new Blocked<T>(new byte[0], new List<List<T>>());
            }
            byte[] body = input.Bytes(length);
            if (body.Length < prefixSize) {
                throw DecodeException.Invalid("list block shorter than its prefix");
            }
            List<List<T>> Blocks = new();
            Blocks.Add(UntilEnd(decoder, body, prefixSize));
            while (true) {
                length = input.U16();
                if (length == 0) {
                    break;
                }
                Blocks.Add(UntilEnd(decoder, input.Bytes(length), 0));
            }
            return new Blocked<T>(J.CopyOf(body, prefixSize), Blocks);
        }
    }

    /// <summary>A vartype list (after its <c>0xAB</c> tag).</summary>
    public sealed record VartypeList(Blocked<VartypeElement> List) {
        public List<VartypeElement> Elements { get {
            return List.Elements;
        } }

        public byte[] Encode() {
            return List.Encode(element => element.Encode());
        }

        public static VartypeList Decode(ByteReader input) {
            return new VartypeList(Blocked<VartypeElement>.Decode(VartypeElement.Decode, 4, input));
        }
    }

    /// <summary>A varname list (after its <c>0xAC</c> tag): names as bytes.</summary>
    public sealed record VarnameList(Blocked<byte[]> List) {
        public List<byte[]> Names { get {
            return List.Elements;
        } }

        public byte[] Encode() {
            return List.Encode(name => new ByteWriter().U8(name.Length).Bytes(name).U8(0).ToByteArray());
        }

        internal static byte[] DecodeName(ByteReader input) {
            int length = input.U8();
            byte[] name = input.Bytes(length);
            if (input.U8() != 0) {
                throw DecodeException.Invalid("name not followed by a zero byte");
            }
            return name;
        }

        public static VarnameList Decode(ByteReader input) {
            return new VarnameList(Blocked<byte[]>.Decode(VarnameList.DecodeName, 0, input));
        }
    }
}
