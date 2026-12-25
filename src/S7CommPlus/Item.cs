using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>
/// One element of an object tree, read as a flat sequence with a stack of open objects and
/// structs (s7commplus-lean <c>Tree.lean</c>):
///
///
///   <c>A1</c> relation id (big-endian), class id, class flags, attribute id (VLQs) and,
///       when the attribute id is not 0, its flags: start of an object;
///   <c>A2</c>: end of an object;
///   <c>A3</c> attribute id and a value (a struct value opens a struct);
///   <c>A4</c> relation id and a big-endian target;
///   <c>AB</c>, <c>AC</c>: vartype and varname lists;
///   inside a struct, a key and a value, or <c>0x00</c> to close it.
/// </summary>
internal interface Item {
    byte[] Encode();

    /// <summary>Whether the item belongs inside a struct.</summary>
    bool InStruct() {
        return false;
    }

    internal sealed record ObjectStart(long RelationId, long ClassId, long ClassFlags, long AttributeId, long AttributeFlags) : Item {
        public byte[] Encode() {
            ByteWriter output = new ByteWriter().U8(0xa1).U32(RelationId).VlqU32(ClassId).VlqU32(ClassFlags)
                    .VlqU32(AttributeId);
            if (AttributeId != 0) {
                output.VlqU32(AttributeFlags);
            }
            return output.ToByteArray();
        }
    }

    internal sealed record ObjectEnd() : Item {
        public byte[] Encode() {
            return new byte[] {(byte) 0xa2};
        }
    }

    internal sealed record Attribute(long Id, Value Value) : Item {
        public byte[] Encode() {
            return new ByteWriter().U8(0xa3).VlqU32(Id).Bytes(Value.Encode()).ToByteArray();
        }
    }

    internal sealed record AttributeStruct(long Id, long StructId) : Item {
        public byte[] Encode() {
            return new ByteWriter().U8(0xa3).VlqU32(Id).U8(0).U8(DataType.STRUCT).U32(StructId).ToByteArray();
        }
    }

    internal sealed record Relation(long Id, long Target) : Item {
        public byte[] Encode() {
            return new ByteWriter().U8(0xa4).VlqU32(Id).U32(Target).ToByteArray();
        }
    }

    internal sealed record Vartypes(TypeInfo.VartypeList List) : Item {
        public byte[] Encode() {
            return ByteWriter.Concat(new byte[] {(byte) 0xab}, List.Encode());
        }
    }

    internal sealed record Varnames(TypeInfo.VarnameList List) : Item {
        public byte[] Encode() {
            return ByteWriter.Concat(new byte[] {(byte) 0xac}, List.Encode());
        }
    }

    internal sealed record Member(long Key, Value Value) : Item {
        public byte[] Encode() {
            return new ByteWriter().VlqU32(Key).Bytes(Value.Encode()).ToByteArray();
        }

        public bool InStruct() {
            return true;
        }
    }

    internal sealed record MemberStruct(long Key, long StructId) : Item {
        public byte[] Encode() {
            return new ByteWriter().VlqU32(Key).U8(0).U8(DataType.STRUCT).U32(StructId).ToByteArray();
        }

        public bool InStruct() {
            return true;
        }
    }

    internal sealed record StructEnd() : Item {
        public byte[] Encode() {
            return new byte[] {0};
        }

        public bool InStruct() {
            return true;
        }
    }

    /// <summary>The items back to back.</summary>
    public static byte[] EncodeAll(List<Item> items) {
        ByteWriter output = new ByteWriter();
        foreach (Item item in items) {
            output.Bytes(item.Encode());
        }
        return output.ToByteArray();
    }

    /// <summary>Whether the next value opens a struct (<c>00 17</c>); then reads its id, else returns -1.</summary>
    private static long StructSlot(ByteReader input) {
        int start = input.Offset;
        int flags = input.U8();
        int datatype = input.U8();
        if (flags == 0x00 && datatype == DataType.STRUCT) {
            return input.U32();
        }
        input.Seek(start);
        return -1;
    }

    private static Item DecodeObjectItem(ByteReader input) {
        int tag = input.U8();
        switch (tag) {
            case 0xa1: {
                long relationId = input.U32();
                long classId = input.VlqU32();
                long classFlags = input.VlqU32();
                long attributeId = input.VlqU32();
                long attributeFlags = attributeId == 0 ? 0 : input.VlqU32();
                return new ObjectStart(relationId, classId, classFlags, attributeId, attributeFlags);
            }
            case 0xa2:
                return new ObjectEnd();
            case 0xa3: {
                long id = input.VlqU32();
                long structId = StructSlot(input);
                return structId >= 0 ? new AttributeStruct(id, structId) : new Attribute(id, Value.Decode(input));
            }
            case 0xa4: {
                long id = input.VlqU32();
                return new Relation(id, input.U32());
            }
            case 0xab:
                return new Vartypes(TypeInfo.VartypeList.Decode(input));
            case 0xac:
                return new Varnames(TypeInfo.VarnameList.Decode(input));
            default:
                throw DecodeException.Invalid("unsupported object element " + tag);
        }
    }

    private static Item DecodeStructItem(ByteReader input) {
        if (input.Peek() == 0x00) {
            input.U8();
            return new StructEnd();
        }
        long key = input.VlqU32();
        if (key == 0) {
            throw DecodeException.Invalid("struct member key 0");
        }
        long structId = StructSlot(input);
        return structId >= 0 ? new MemberStruct(key, structId) : new Member(key, Value.Decode(input));
    }

    /// <summary>Decodes one complete object tree, from its <c>A1</c> until the outermost object closes.</summary>
    public static List<Item> DecodeTree(ByteReader input) {
        List<Item> items = new();
        LinkedList<bool> stack = new(); // true: struct
        while (true) {
            bool inStruct = stack.Count != 0 && stack.Peek();
            Item item = inStruct ? DecodeStructItem(input) : DecodeObjectItem(input);
            if (stack.IsEmpty() && !(item is ObjectStart)) {
                throw DecodeException.Invalid("object tree does not start with an object");
            }
            items.Add(item);
            if (item is ObjectStart) {
                stack.Push(false);
            } else if (item is ObjectEnd || item is StructEnd) {
                stack.Pop();
                if (stack.IsEmpty()) {
                    return items;
                }
            } else if (item is AttributeStruct || item is MemberStruct) {
                stack.Push(true);
            }
        }
    }
}
