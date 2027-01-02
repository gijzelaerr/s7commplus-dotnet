#nullable enable

using System.Globalization;
using System.Numerics;
using System.Text;

namespace S7CommPlus;

/// <summary>An object of an EXPLORE reply with its own attributes and the objects in it.</summary>
internal sealed class Explored {
    internal readonly long RelationId;
    internal readonly long ClassId;

    /// <summary>The attributes by id; null for one that is a struct.</summary>
    internal readonly Dictionary<long, Value?> Attributes = new();
    internal readonly List<Explored> Children = new();

    private Explored(long relationId, long classId) {
        RelationId = relationId;
        ClassId = classId;
    }

    /// <summary>The object trees from here on, while each starts with <c>A1</c>.</summary>
    internal static List<List<Item>> Trees(ByteReader input) {
        List<List<Item>> trees = new();
        while (input.Peek() == Protocol.Element.START_OF_OBJECT) {
            trees.Add(Item.DecodeTree(input));
        }
        return trees;
    }

    /// <summary>The outermost objects of decoded trees.</summary>
    internal static List<Explored> Of(List<List<Item>> trees) {
        List<Explored> roots = new();
        foreach (List<Item> tree in trees) {
            Stack<Explored> open = new();
            foreach (Item item in tree) {
                switch (item) {
                    case Item.ObjectStart start:
                        Explored started = new(start.RelationId, start.ClassId);
                        (open.Count == 0 ? roots : open.Peek().Children).Add(started);
                        open.Push(started);
                        break;
                    case Item.ObjectEnd:
                        open.Pop();
                        break;
                    case Item.Attribute attribute:
                        open.Peek().Attributes[attribute.Id] = attribute.Value;
                        break;
                    case Item.AttributeStruct structure:
                        open.Peek().Attributes[structure.Id] = null;
                        break;
                }
            }
        }
        return roots;
    }

    /// <summary>
    /// The outermost objects of an EXPLORE reply whose return value was checked. A PLC sends the ExploreId, and the
    /// IntegrityId in a session with one, before the objects.
    /// </summary>
    internal static List<Explored> Parse(byte[] reply, bool integrityId) {
        try {
            ByteReader input = new(reply);
            input.VlqU64();
            if (!input.AtEnd() && input.Peek() != Protocol.Element.START_OF_OBJECT) {
                input.U32();
                if (integrityId) {
                    input.VlqU32();
                }
            }
            return Of(Trees(input));
        } catch (DecodeException e) {
            throw new S7CommPlusException("EXPLORE reply is truncated or malformed: " + e.Message, e);
        }
    }

    /// <summary>The object and everything in it, each object before its children.</summary>
    internal List<Explored> Walk() {
        List<Explored> output = new();
        Stack<Explored> pending = new([this]);
        while (pending.TryPop(out Explored? next)) {
            output.Add(next);
            for (int i = next.Children.Count - 1; i >= 0; i--) {
                pending.Push(next.Children[i]);
            }
        }
        return output;
    }

    internal static Explored Find(List<Explored> roots, long relationId) {
        return roots.SelectMany(root => root.Walk()).FirstOrDefault(found => found.RelationId == relationId)
                ?? throw new S7CommPlusException(J.Format("EXPLORE reply holds no object 0x%08X", relationId));
    }

    private PValue? ScalarOf(long id, int datatype) {
        return Attributes.GetValueOrDefault(id) is Value.Scalar scalar && scalar.Datatype == datatype ? scalar.Value : null;
    }

    /// <summary>A BLOB attribute, or null.</summary>
    internal byte[]? Blob(long id) => ScalarOf(id, DataType.BLOB)?.Data;

    /// <summary>The BLOBs of a sparse array by key; of a repeated key the last one counts.</summary>
    internal SortedDictionary<long, byte[]> SparseBlobs(long id) {
        SortedDictionary<long, byte[]> output = new();
        if (Attributes.GetValueOrDefault(id) is Value.Sparse {Datatype: DataType.BLOB} sparse) {
            foreach (Value.Entry entry in sparse.Entries) {
                output[entry.Key] = entry.Value.Data;
            }
        }
        return output;
    }

    /// <summary>A BLOB attribute, or the first BLOB of a sparse array that holds something; empty without one.</summary>
    internal byte[] FirstBlob(long id) {
        return Blob(id) ?? SparseBlobs(id).Values.FirstOrDefault(entry => entry.Length > 0) ?? [];
    }

    /// <summary>An integer attribute that is not negative; null without one.</summary>
    internal ulong? Unsigned(long id) {
        string? text = Attributes.GetValueOrDefault(id) is Value value && value.Datatype != DataType.BOOL ? ObjectTree.PythonInt(value) : null;
        return text == null || BigInteger.Parse(text, CultureInfo.InvariantCulture) is var number && number.Sign < 0 ? null : (ulong) number;
    }

    /// <summary>A BOOL attribute, or null.</summary>
    internal bool? Bool(long id) => ScalarOf(id, DataType.BOOL) is PValue value ? value.Bits() != 0 : null;

    /// <summary>A WSTRING attribute; empty without one.</summary>
    internal string Text(long id) => ScalarOf(id, DataType.WSTRING) is PValue value ? Encoding.UTF8.GetString(value.Data) : "";
}
