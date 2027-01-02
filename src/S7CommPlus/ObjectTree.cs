using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>Queries over a decoded object tree.</summary>
internal static class ObjectTree {

    /// <summary>
    /// The attributes (<c>Item.Attribute</c> or <c>Item.AttributeStruct</c>) of the tree's
    /// outermost object, in order, leaving out those of nested objects and struct members.
    /// </summary>
    public static List<Item> TopAttributes(List<Item> items) {
        List<Item> result = new();
        int objects = 0;
        int structs = 0;
        foreach (Item item in items) {
            if (objects == 1 && structs == 0 && (item is Item.Attribute || item is Item.AttributeStruct)) {
                result.Add(item);
            }
            if (item is Item.ObjectStart) {
                objects++;
            } else if (item is Item.ObjectEnd) {
                objects--;
            } else if (item is Item.AttributeStruct || item is Item.MemberStruct) {
                structs++;
            } else if (item is Item.StructEnd) {
                structs--;
            }
        }
        return result;
    }

    /// <summary>The last attribute value with this id anywhere in the tree, or null.</summary>
    public static Value Attribute(List<Item> items, long id) {
        Value found = null;
        foreach (Item item in items) {
            if (item is Item.Attribute && ((Item.Attribute) item).Id == id) {
                found = ((Item.Attribute) item).Value;
            }
        }
        return found;
    }

    /// <summary>
    /// The decimal integer Python's <c>int()</c> gives a scalar of an integer datatype, or null
    /// for other values.
    /// </summary>
    public static string PythonInt(Value value) {
        if (!(value is Value.Scalar)) {
            return null;
        }
        PValue v = ((Value.Scalar) value).Value;
        long bits = v.Bits();
        switch (v.Datatype) {
            case DataType.BOOL:
                return bits == 0 ? "0" : "1";
            case DataType.USINT: case DataType.BYTE: case DataType.UINT: case DataType.WORD:
            case DataType.UDINT: case DataType.AID: case DataType.DWORD: case DataType.RID:
                return J.LongToString(bits);
            case DataType.SINT:
                return J.LongToString((sbyte) bits);
            case DataType.INT:
                return J.LongToString((short) bits);
            case DataType.DINT: case DataType.LINT: case DataType.TIMESPAN:
                return J.LongToString(bits);
            case DataType.ULINT: case DataType.LWORD: case DataType.TIMESTAMP:
                return J.ToUnsignedString(bits);
            default:
                return null;
        }
    }
}
