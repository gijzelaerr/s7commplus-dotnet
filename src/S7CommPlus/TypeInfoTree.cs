using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>
/// The type information of an EXPLORE of the OMS type-info container, and the tag list browse
/// builds from it: a port of s7commplus <c>typeinfo.py</c> (PObject stream, POffsetInfoType,
/// the symbol tree and its flattening), kept to the same tolerances so that both list the same
/// tags. Unlike <c>TypeInfo</c>, the corpus codec, the vartype and varname lists here read
/// elements until each block is consumed, as s7commplus does.
/// </summary>
internal static class TypeInfoTree {

    internal const int START_OF_OBJECT = 0xa1;
    internal const int TERMINATING_OBJECT = 0xa2;
    internal const int ATTRIBUTE = 0xa3;
    internal const int VARTYPE_LIST = 0xab;
    internal const int VARNAME_LIST = 0xac;
    /// <summary>The class id of the container object holding the per-type objects.</summary>
    internal const long CLASS_OMS_TYPE_INFO_CONTAINER = 534;
    /// <summary>The attribute with a struct's byte size (TI_TComSize), a big-endian u32.</summary>
    internal const long TI_TCOM_SIZE = 1502;
    /// <summary>Nesting deeper than this is refused (Python stops at its recursion limit).</summary>
    private const int MAX_DEPTH = 256;

    /// <summary>A native process area: its tag-name prefix, access RID and synthetic type-info id.</summary>
    public sealed record ProcessArea(string Name, long AccessRid, long TypeInfoRid) {}

    public static readonly List<ProcessArea> PROCESS_AREAS = J.ListOf(
            new ProcessArea("IArea", Protocol.Ids.NATIVE_THE_I_AREA_RID, 0x90010000L),
            new ProcessArea("QArea", Protocol.Ids.NATIVE_THE_Q_AREA_RID, 0x90020000L),
            new ProcessArea("MArea", Protocol.Ids.NATIVE_THE_M_AREA_RID, 0x90030000L),
            new ProcessArea("S7Timers", Protocol.Ids.NATIVE_THE_S7_TIMERS_RID, 0x90050000L),
            new ProcessArea("S7Counters", Protocol.Ids.NATIVE_THE_S7_COUNTERS_RID, 0x90060000L));

    /// <summary>A bounds-checked cursor; little-endian unless the method says otherwise.</summary>
    internal sealed class Cursor {
        internal byte[] data;
        internal int offset;

        internal Cursor(byte[] data, int offset) {
            this.data = data;
            this.offset = offset;
        }

        private void Need(int n) {
            if (offset < 0 || n > data.Length - offset) {
                throw DecodeException.Invalid("type information truncated at offset " + offset);
            }
        }

        internal int U8() {
            Need(1);
            return data[offset++] & 0xff;
        }

        internal int U16be() {
            Need(2);
            int v = (data[offset] & 0xff) << 8 | (data[offset + 1] & 0xff);
            offset += 2;
            return v;
        }

        internal long U32be() {
            Need(4);
            long v = (data[offset] & 0xffL) << 24 | (data[offset + 1] & 0xffL) << 16 | (data[offset + 2] & 0xffL) << 8
                    | (data[offset + 3] & 0xffL);
            offset += 4;
            return v;
        }

        internal int U16() {
            Need(2);
            int v = (data[offset] & 0xff) | (data[offset + 1] & 0xff) << 8;
            offset += 2;
            return v;
        }

        internal long U32() {
            Need(4);
            long v = (data[offset] & 0xffL) | (data[offset + 1] & 0xffL) << 8 | (data[offset + 2] & 0xffL) << 16
                    | (data[offset + 3] & 0xffL) << 24;
            offset += 4;
            return v;
        }

        internal long I32() {
            return (int) U32();
        }

        internal void Skip(int n) {
            Need(n);
            offset += n;
        }

        internal long Vlq() {
            Need(1);
            S7CommPlus.Vlq.Decoded d = S7CommPlus.Vlq.DecodeUInt32(data, offset);
            offset += d.Consumed;
            return d.Value;
        }
    }

    /// <summary>The address and dimension information of a vartype element (POffsetInfoType).</summary>
    public sealed class OffsetInfo {
        public int code;
        public long optAddr;
        public long nonoptAddr;
        public int unspecified1;
        public int unspecified2;
        public long arrayLowerBound;
        public long arrayElementCount;
        public long[] mdimLowerBounds = new long[6];
        public long[] mdimElementCount = new long[6];
        public long nonoptStructSize;
        public long optStructSize;
        public long relationId;
        public bool oneDim;
        public bool multiDim;
        public bool hasRelation;
    }

    private static void ReadMdim(Cursor input, OffsetInfo oi) {
        for (int i = 0; i < 6; i++) {
            oi.mdimLowerBounds[i] = input.I32();
        }
        for (int i = 0; i < 6; i++) {
            oi.mdimElementCount[i] = input.U32();
        }
    }

    private static void ReadArrayHead(Cursor input, OffsetInfo oi) {
        oi.unspecified1 = input.U16();
        oi.unspecified2 = input.U16();
        oi.optAddr = input.U32();
        oi.nonoptAddr = input.U32();
        oi.arrayLowerBound = input.I32();
        oi.arrayElementCount = input.U32();
    }

    internal static OffsetInfo ParseOffsetInfo(Cursor input, int type) {
        OffsetInfo oi = new OffsetInfo();
        oi.code = type;
        switch (type) {
            case 1: case 8: {
                int a = input.U16();
                int b = input.U16();
                if (type == 8) {
                    oi.optAddr = a;
                    oi.nonoptAddr = b;
                } else {
                    oi.nonoptAddr = a;
                    oi.optAddr = b;
                }
                return oi;
            }
            case 2: case 9: {
                int a = input.U16();
                int b = input.U16();
                oi.optAddr = input.U32();
                oi.nonoptAddr = input.U32();
                // The struct-member form (2) sends the declared length second, like Std (1).
                oi.unspecified1 = type == 2 ? b : a;
                oi.unspecified2 = type == 2 ? a : b;
                return oi;
            }
            case 3: case 10:
                ReadArrayHead(input, oi);
                oi.oneDim = true;
                return oi;
            case 4: case 11:
                ReadArrayHead(input, oi);
                ReadMdim(input, oi);
                oi.multiDim = true;
                return oi;
            case 5: case 12:
                oi.unspecified1 = input.U16();
                oi.unspecified2 = input.U16();
                oi.optAddr = input.U32();
                oi.nonoptAddr = input.U32();
                oi.relationId = input.U32();
                input.Skip(16);
                oi.hasRelation = true;
                return oi;
            case 6: case 13:
                ReadArrayHead(input, oi);
                oi.nonoptStructSize = input.U32();
                oi.optStructSize = input.U32();
                oi.relationId = input.U32();
                input.Skip(16);
                oi.hasRelation = true;
                oi.oneDim = true;
                return oi;
            case 7: case 14:
                ReadArrayHead(input, oi);
                ReadMdim(input, oi);
                oi.nonoptStructSize = input.U32();
                oi.optStructSize = input.U32();
                oi.relationId = input.U32();
                input.Skip(16);
                oi.hasRelation = true;
                oi.multiDim = true;
                return oi;
            case 15:
                oi.unspecified1 = input.U16();
                oi.unspecified2 = input.U16();
                oi.optAddr = input.U32();
                oi.nonoptAddr = input.U32();
                oi.relationId = input.U32();
                input.Skip(24);
                oi.hasRelation = true;
                return oi;
            case 0: {
                oi.unspecified1 = input.U16();
                oi.unspecified2 = input.U16();
                oi.optAddr = input.U32();
                oi.nonoptAddr = input.U32();
                oi.relationId = input.U32();
                input.Skip(16);
                input.Skip(8);
                oi.arrayElementCount = input.U32();
                input.Skip(12);
                ReadMdim(input, oi);
                oi.hasRelation = true;
                return oi;
            }
            default:
                throw DecodeException.Invalid("unsupported offset info type " + type);
        }
    }

    /// <summary>One member of a type: its LID, CRC, software datatype, flags and offset information.</summary>
    public sealed class VartypeElement {
        public long lid;
        public long symbolCrc;
        public int softdatatype;
        public int attributeFlags;
        public int bitOffsetFlags;
        public OffsetInfo offsetInfo;

        internal int OffsetInfoType() {
            return (attributeFlags >>> 12) & 0x0f;
        }

        internal int AttributeBitOffset() {
            return attributeFlags & 0x07;
        }

        internal int NonoptBitOffset { get {
            return (bitOffsetFlags & 0x70) >>> 4;
        } }

        internal int OptBitOffset { get {
            return bitOffsetFlags & 0x07;
        } }

        internal bool Classic() {
            return (bitOffsetFlags & 0x08) != 0;
        }
    }

    private static VartypeElement ParseVartypeElement(Cursor input) {
        VartypeElement el = new VartypeElement();
        el.lid = input.U32();
        el.symbolCrc = input.U32();
        el.softdatatype = input.U8();
        el.attributeFlags = input.U16be();
        el.bitOffsetFlags = input.U8();
        el.offsetInfo = ParseOffsetInfo(input, el.OffsetInfoType());
        return el;
    }

    private static List<VartypeElement> ParseVartypeList(Cursor input) {
        List<VartypeElement> elements = new();
        bool first = true;
        while (true) {
            int length = input.U16be();
            if (length == 0) {
                return elements;
            }
            int end = input.offset + length;
            if (first) {
                input.Skip(4); // FirstId
                first = false;
            }
            while (input.offset < end) {
                elements.Add(ParseVartypeElement(input));
            }
        }
    }

    /// <summary>The members of a type from its vartype and varname lists, each from its first block on.</summary>
    internal static PObject TypeOf(long relationId, byte[] vartypes, byte[] varnames) {
        return new PObject {
            relationId = relationId,
            vartypes = ParseVartypeList(new Cursor(vartypes, 0)),
            varnames = ParseVarnameList(new Cursor(varnames, 0)),
        };
    }

    private static List<string> ParseVarnameList(Cursor input) {
        List<string> names = new();
        while (true) {
            int length = input.U16be();
            if (length == 0) {
                return names;
            }
            int end = input.offset + length;
            while (input.offset < end) {
                int n = input.U8();
                int start = input.offset;
                input.Skip(n);
                names.Add(J.NewString(input.data, start, n, Encoding.UTF8));
                input.Skip(1);
            }
        }
    }

    /// <summary>A node of the object tree: one type, container or nested object.</summary>
    public sealed class PObject {
        public long relationId;
        public long classId;
        public readonly Dictionary<long, byte[]> attributes = new();
        public List<VartypeElement> vartypes = new();
        public List<string> varnames = new();
        public readonly List<PObject> objects = new();
    }

    private static PObject ParseObject(Cursor input, int depth) {
        if (depth > MAX_DEPTH) {
            throw DecodeException.Invalid("type information nested too deeply");
        }
        if (input.U8() != START_OF_OBJECT) {
            throw DecodeException.Invalid("expected an object start at offset " + (input.offset - 1));
        }
        PObject obj = new PObject();
        obj.relationId = input.U32be();
        obj.classId = input.Vlq();
        input.Vlq(); // class flags
        input.Vlq(); // attribute id
        while (input.offset < input.data.Length) {
            int tag = input.data[input.offset] & 0xff;
            if (tag == TERMINATING_OBJECT) {
                input.offset++;
                break;
            }
            if (tag == ATTRIBUTE) {
                input.offset++;
                long id = input.Vlq();
                RawValues.Decoded value = RawValues.Decode(input.data, input.offset);
                input.offset += value.Consumed;
                obj.attributes.Put(id, value.Bytes);
            } else if (tag == VARTYPE_LIST) {
                input.offset++;
                obj.vartypes = ParseVartypeList(input);
            } else if (tag == VARNAME_LIST) {
                input.offset++;
                obj.varnames = ParseVarnameList(input);
            } else if (tag == START_OF_OBJECT) {
                obj.objects.Add(ParseObject(input, depth + 1));
            } else {
                input.offset++; // unknown tag, skipped as s7commplus does
            }
        }
        return obj;
    }

    /// <summary>The objects starting at <c>offset</c>, one after another (s7commplus <c>typeinfo.parse_object_list</c>).</summary>
    internal static List<PObject> ParseObjects(byte[] data, int offset) {
        return ParseObjectList(new Cursor(data, offset));
    }

    /// <summary>
    /// One attribute of the object <c>relationId</c> in an EXPLORE reply, or null when the PLC
    /// reported an error, the object or attribute is absent, or the reply does not parse (as
    /// s7commplus <c>find_object_attribute</c>: the first 8 object starts are tried).
    /// </summary>
    internal static byte[] FindObjectAttribute(byte[] reply, long relationId, long attributeId) {
        int offset;
        try {
            Vlq.Decoded returnValue = Vlq.DecodeUInt32(reply, 0);
            if (returnValue.Value != 0) {
                return null;
            }
            offset = returnValue.Consumed;
        } catch (Exception e) when (e is not S7CommPlusException) {
            return null;
        }
        for (int candidate = 0; candidate < 8; candidate++) {
            while (offset < reply.Length && (reply[offset] & 0xff) != Protocol.Element.START_OF_OBJECT) {
                offset++;
            }
            if (offset >= reply.Length) {
                break;
            }
            LinkedList<PObject> pending = new();
            try {
                pending.AddAll(ParseObjects(reply, offset));
            } catch (Exception) {
                pending.Clear();
            }
            while (pending.Count != 0) {
                PObject obj = pending.Last!.Value;
                pending.RemoveLast();
                if (obj.relationId == relationId && obj.attributes.ContainsKey(attributeId)) {
                    return obj.attributes.Get(attributeId);
                }
                pending.AddAll(obj.objects);
            }
            offset++;
        }
        return null;
    }

    /// <summary>Where the object starting at <c>offset</c> ends (s7commplus <c>typeinfo.parse_object</c>).</summary>
    internal static int SkipObject(byte[] data, int offset) {
        Cursor input = new Cursor(data, offset);
        ParseObject(input, 0);
        return input.offset;
    }

    private static List<PObject> ParseObjectList(Cursor input) {
        List<PObject> objects = new();
        while (input.offset < input.data.Length && (input.data[input.offset] & 0xff) == START_OF_OBJECT) {
            objects.Add(ParseObject(input, 0));
        }
        return objects;
    }

    private static PObject FindContainer(List<PObject> objects, long classId) {
        foreach (PObject obj in objects) {
            if (obj.classId == classId) {
                return obj;
            }
            PObject found = FindContainer(obj.objects, classId);
            if (found != null) {
                return found;
            }
        }
        return null;
    }

    /// <summary>
    /// The per-type objects of an EXPLORE reply of the type-info container: the children of the
    /// container object, or an empty list without one.
    /// </summary>
    public static List<PObject> ExtractTypeInfoObjects(byte[] reply) {
        try {
            Cursor input = new Cursor(reply, 0);
            input.Vlq(); // return value
            while (input.offset < reply.Length && (reply[input.offset] & 0xff) != START_OF_OBJECT) {
                input.offset++;
            }
            if (input.offset >= reply.Length) {
                return [];
            }
            PObject container = FindContainer(ParseObjectList(input), CLASS_OMS_TYPE_INFO_CONTAINER);
            return container == null ? [] : container.objects;
        } catch (DecodeException e) {
            throw new S7CommPlusException("Type-info response is truncated or malformed: " + e.Message, e);
        }
    }

    internal enum NodeType { UNDEFINED, ROOT, ARRAY, STRUCT_ARRAY }

    /// <summary>A node of the symbol tree.</summary>
    internal sealed class Node {
        internal NodeType type = NodeType.UNDEFINED;
        internal string name = "";
        internal long accessId;
        internal int softdatatype;
        internal long relationId;
        internal VartypeElement vte;
        internal long arrayOffsetOpt;
        internal long arrayOffsetNonopt;
        internal long arrayBitOffsetNonopt;
        internal List<Node> children = new();

        internal static Node Root(string name, long accessId, long relationId) {
            Node node = new Node();
            node.type = NodeType.ROOT;
            node.name = name;
            node.accessId = accessId;
            node.relationId = relationId;
            return node;
        }
    }

    private static long TcomSize(PObject obj) {
        if (obj == null) {
            return 0;
        }
        byte[] raw = obj.attributes.Get(TI_TCOM_SIZE);
        if (raw == null || raw.Length == 0) {
            return 0;
        }
        long value = 0;
        for (int i = 0; i < Math.Min(raw.Length, 4); i++) {
            value = value << 8 | raw[i];
        }
        return value;
    }

    private static PObject FindType(List<PObject> objects, long relationId) {
        foreach (PObject obj in objects) {
            if (obj.relationId == relationId) {
                return obj;
            }
        }
        return null;
    }

    /// <summary>Expands each root node against its type object, in place.</summary>
    internal static void BuildTree(List<Node> roots, List<PObject> types) {
        foreach (Node node in roots) {
            if (node.type != NodeType.ROOT) {
                continue;
            }
            PObject obj = FindType(types, node.relationId);
            if (obj != null) {
                AddSubnodes(node, obj, types, 0);
            }
        }
    }

    private static long[] NonoptElementOffset(VartypeElement vte, long accessId, long elementOffset) {
        if (vte.softdatatype == Softdatatype.BOOL) {
            return new long[] {J.FloorDiv(accessId, 8), J.FloorMod(accessId, 8)};
        }
        return new long[] {elementOffset, 0};
    }

    private static void AddSubnodes(Node node, PObject obj, List<PObject> types, int depth) {
        if (depth > MAX_DEPTH) {
            throw new S7CommPlusException("Type information nests types too deeply (a cycle?)");
        }
        for (int i = 0; i < obj.vartypes.Size(); i++) {
            VartypeElement vte = obj.vartypes.Get(i);
            Node sub = new Node();
            sub.name = i < obj.varnames.Size() ? obj.varnames.Get(i) : "";
            sub.accessId = vte.lid;
            sub.softdatatype = vte.softdatatype;
            sub.vte = vte;
            node.children.Add(sub);
            OffsetInfo oi = vte.offsetInfo;
            if (oi.oneDim) {
                for (long elem = 0; elem < oi.arrayElementCount; elem++) {
                    string label = "[" + (elem + oi.arrayLowerBound) + "]";
                    Node arr = new Node();
                    arr.name = label;
                    arr.accessId = elem;
                    arr.softdatatype = vte.softdatatype;
                    arr.vte = vte;
                    if (oi.hasRelation) {
                        PObject structType = FindType(types, oi.relationId);
                        arr.type = NodeType.STRUCT_ARRAY;
                        arr.relationId = oi.relationId;
                        arr.arrayOffsetOpt = elem * oi.optStructSize;
                        arr.arrayOffsetNonopt = elem * TcomSize(structType);
                        sub.children.Add(arr);
                        if (structType != null) {
                            AddSubnodes(arr, structType, types, depth + 1);
                        }
                    } else {
                        long stride = Softdatatype.Size(vte.softdatatype, oi.unspecified1);
                        long[] nonopt = NonoptElementOffset(vte, elem, elem * stride);
                        arr.type = NodeType.ARRAY;
                        arr.arrayOffsetOpt = elem * stride;
                        arr.arrayOffsetNonopt = nonopt[0];
                        arr.arrayBitOffsetNonopt = nonopt[1];
                        sub.children.Add(arr);
                    }
                }
            } else if (oi.multiDim) {
                AddMdimSubnodes(sub, vte, oi, types, depth);
            } else if (oi.hasRelation) {
                PObject structType = FindType(types, oi.relationId);
                if (structType != null) {
                    AddSubnodes(sub, structType, types, depth + 1);
                }
            }
        }
    }

    private static void AddMdimSubnodes(Node sub, VartypeElement vte, OffsetInfo oi, List<PObject> types, int depth) {
        long[] counts = oi.mdimElementCount;
        long[] lowers = oi.mdimLowerBounds;
        int dimensions = 0;
        foreach (long c in counts) {
            if (c > 0) {
                dimensions++;
            }
        }
        PObject structType = oi.hasRelation ? FindType(types, oi.relationId) : null;
        long stride = oi.hasRelation ? TcomSize(structType) : Softdatatype.Size(vte.softdatatype, oi.unspecified1);
        long[] xx = new long[6];
        long arrId = 0;
        for (long n = 1; n <= oi.arrayElementCount; n++) {
            StringBuilder label = new StringBuilder("[");
            for (int j = dimensions - 1; j >= 0; j--) {
                label.Append(xx[j] + lowers[j]);
                if (j > 0) {
                    label.Append(',');
                }
            }
            label.Append(']');
            long elementOffset = (n - 1) * stride;
            Node arr = new Node();
            arr.name = label.ToString();
            arr.accessId = arrId;
            arr.softdatatype = vte.softdatatype;
            arr.vte = vte;
            if (oi.hasRelation) {
                arr.type = NodeType.STRUCT_ARRAY;
                arr.relationId = oi.relationId;
                arr.arrayOffsetOpt = (n - 1) * oi.optStructSize;
                arr.arrayOffsetNonopt = elementOffset;
                sub.children.Add(arr);
                if (structType != null) {
                    AddSubnodes(arr, structType, types, depth + 1);
                }
            } else {
                long[] nonopt = NonoptElementOffset(vte, arrId, elementOffset);
                arr.type = NodeType.ARRAY;
                arr.arrayOffsetOpt = elementOffset;
                arr.arrayOffsetNonopt = nonopt[0];
                arr.arrayBitOffsetNonopt = nonopt[1];
                sub.children.Add(arr);
            }
            xx[0]++;
            if ((vte.softdatatype == Softdatatype.BOOL || vte.softdatatype == Softdatatype.BBOOL) && xx[0] >= counts[0]
                    && counts[0] % 8 != 0) {
                arrId += 8 - (xx[0] % 8); // rows of bits pad up to a byte
            }
            for (int dim = 0; dim < 5; dim++) {
                if (xx[dim] >= counts[dim]) {
                    xx[dim] = 0;
                    xx[dim + 1]++;
                }
            }
            arrId++;
        }
    }

    private static List<ArrayDimension> ArrayDimensions(VartypeElement vte) {
        List<ArrayDimension> dims = new();
        if (vte == null) {
            return dims;
        }
        OffsetInfo oi = vte.offsetInfo;
        if (oi.multiDim) {
            for (int i = 0; i < 6; i++) {
                if (oi.mdimElementCount[i] > 0) {
                    dims.Add(new ArrayDimension(oi.mdimLowerBounds[i], oi.mdimElementCount[i]));
                }
            }
        } else if (oi.oneDim) {
            dims.Add(new ArrayDimension(oi.arrayLowerBound, oi.arrayElementCount));
        }
        return dims;
    }

    /// <summary>Walks each populated root and lists its readable tags.</summary>
    internal static List<Tag> Flatten(List<Node> roots) {
        List<Tag> result = new();
        foreach (Node root in roots) {
            if (root.children.Count != 0) {
                Walk(root, "", "", 0, 0, [], result);
            }
        }
        return result;
    }

    private sealed record Frame(Node Node, string Names, string AccessIds, long Opt, long Nonopt, List<ArrayDimension> Dims,
            VartypeElement Declared) {}

    private static void Walk(Node start, string names0, string ids0, long opt0, long nonopt0, List<ArrayDimension> dims0,
            List<Tag> result) {
        // Iterative depth-first walk in child order, so a deep tree cannot overflow the stack.
        LinkedList<Frame> stack = new();
        stack.Push(new Frame(start, names0, ids0, opt0, nonopt0, dims0, null));
        while (stack.Count != 0) {
            Frame f = stack.Pop();
            Node node = f.Node;
            string names;
            string ids;
            string hex = J.ToHexString(node.accessId).ToUpperInvariant();
            switch (node.type) {
                case NodeType.ROOT:
                    names = f.Names + node.name;
                    ids = f.AccessIds + hex;
                    break;
                case NodeType.ARRAY:
                    names = f.Names + node.name;
                    ids = f.AccessIds + "." + hex;
                    break;
                case NodeType.STRUCT_ARRAY:
                    names = f.Names + node.name;
                    ids = f.AccessIds + "." + hex + ".1";
                    break;
                default:
                    names = f.Names + "." + node.name;
                    ids = f.AccessIds + "." + hex;
                    break;
            }
            List<ArrayDimension> dims = f.Dims;
            if (node.type == NodeType.ARRAY || node.type == NodeType.STRUCT_ARRAY) {
                dims = new(dims);
                dims.AddAll(ArrayDimensions(node.vte));
            }
            VartypeElement declared = f.Declared ?? node.vte; // the block's own member
            long opt = f.Opt;
            long nonopt = f.Nonopt;
            if (node.children.Count != 0) {
                if (node.type == NodeType.ARRAY) {
                    opt = node.vte.offsetInfo.optAddr;
                    nonopt = node.vte.offsetInfo.nonoptAddr;
                } else if (node.type == NodeType.STRUCT_ARRAY) {
                    opt += node.arrayOffsetOpt;
                    nonopt += node.arrayOffsetNonopt;
                } else if (node.vte != null) {
                    opt += node.vte.offsetInfo.optAddr;
                    nonopt += node.vte.offsetInfo.nonoptAddr;
                }
                for (int i = node.children.Size() - 1; i >= 0; i--) {
                    Node child = node.children.Get(i);
                    long childOpt = opt;
                    long childNonopt = nonopt;
                    if (child.type == NodeType.ARRAY) {
                        childOpt += child.arrayOffsetOpt;
                        childNonopt += child.arrayOffsetNonopt;
                    }
                    stack.Push(new Frame(child, names, ids, childOpt, childNonopt, dims, declared));
                }
                continue;
            }
            if (!Softdatatype.IsLeaf(node.softdatatype)) {
                continue;
            }
            VartypeElement vte = node.vte;
            long optAddress;
            long nonoptAddress;
            if (node.type == NodeType.ARRAY) {
                optAddress = opt;
                nonoptAddress = nonopt;
            } else {
                optAddress = opt + vte.offsetInfo.optAddr;
                nonoptAddress = nonopt + vte.offsetInfo.nonoptAddr;
            }
            int optBit = 0;
            long nonoptBit = 0;
            if (node.softdatatype == Softdatatype.BOOL && vte != null) {
                // A top-level member (POffsetInfoType 8) keeps both bits in the BitoffsetinfoFlags (an
                // S7-1500, FW V2.9; s7commplus-python #310); a struct member keeps its bit in the AttributeFlags.
                bool topLevel = vte.OffsetInfoType() == 8;
                optBit = topLevel ? vte.OptBitOffset : vte.AttributeBitOffset();
                nonoptBit = topLevel || vte.Classic() ? vte.NonoptBitOffset : vte.AttributeBitOffset();
            } else if (node.softdatatype == Softdatatype.BBOOL && vte != null) {
                optBit = vte.OptBitOffset;
            }
            if (node.type == NodeType.ARRAY && node.softdatatype == Softdatatype.BOOL) {
                nonoptBit = node.arrayBitOffsetNonopt;
            }
            result.Add(new Tag(names, ids, node.softdatatype, optAddress, optBit, nonoptAddress, (int) nonoptBit,
                    vte == null ? 0 : (uint) vte.symbolCrc, dims, vte == null ? 0 : vte.offsetInfo.unspecified1) {
                DeclaredFlags = declared == null ? (0, 0) : (declared.attributeFlags, declared.bitOffsetFlags),
            });
        }
    }
}
