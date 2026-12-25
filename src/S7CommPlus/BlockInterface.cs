using System.Xml;
using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>
/// A block's interface, parsed from its <c>&lt;BlockInterface&gt;</c> document (a port of s7commplus
/// <c>block_interface</c>): its members, the block it copies (the FB of an instance DB, the UDT
/// of a DB declared of a UDT) and the other types it references. <c>ResolveIdPath</c> turns the
/// colon-joined id paths of <c>LineComm</c> comments into member names.
/// </summary>
internal sealed record BlockInterface(List<BlockInterface.Member> Members, string Source, HashSet<string> References, string Kind) {
    private static readonly Logger LOG = Logger.GetLogger(typeof(BlockInterface));


    /// <summary>The interface-description dictionary kinds, most preferred first.</summary>
    internal static readonly List<string> INTFDESC_KINDS = J.ListOf("DebugInfo IntfDesc", "IntfDesc");

    /// <summary>The part kinds that embed the FB or UDT a DB is declared with.</summary>
    private static readonly List<string> SOURCE_KINDS = J.ListOf("BlockSource", "DataTypeSource");

    // A quoted UDT or FB name a member type is, bare or as the element type of an array.
    private static readonly System.Text.RegularExpressions.Regex TYPE_BLOCK = new("(?:Array\\[.*\\] of )?\"([^\"]+)\"");
    private static readonly System.Text.RegularExpressions.Regex ARRAY_PREFIX = new("Array\\[[^\\]]*\\] of ");
    private static readonly System.Text.RegularExpressions.Regex ID_PATH_SEGMENT = new("(\\d{1,10})(\\[-?\\d{1,10}(?:,-?\\d{1,10})*])?");

    // Siemens SoftDataType names as s7commplus block_interface.SOFTDATATYPE spells them.
    private static readonly Dictionary<int, string> SOFTDATATYPE = new();

    static BlockInterface() {
        object[] names = {0, "Void", 1, "Bool", 2, "byte", 3, "Char", 4, "Word", 5, "Int", 6, "DWord", 7, "DInt",
            8, "Real", 9, "Date", 10, "TimeOfDay", 11, "Time", 12, "S5Time", 13, "S5Count", 14, "DateAndTime",
            15, "InternetTime", 16, "Array", 17, "Struct", 18, "EndStruct", 19, "string", 20, "Pointer", 21, "MultiFB",
            22, "Any", 23, "BlockFB", 24, "BlockFC", 25, "BlockDB", 26, "BlockSDB", 28, "Counter", 29, "Timer",
            30, "IEC_COUNTER", 31, "IEC_TIMER", 37, "BlockUDT", 40, "BBool", 48, "LReal", 49, "ULInt", 50, "LInt",
            51, "LWord", 52, "USInt", 53, "UInt", 54, "UDInt", 55, "SInt", 61, "WChar", 62, "WString", 63, "Variant",
            64, "LTime", 65, "LTimeOfDay", 66, "LDT", 67, "DTL", 68, "IEC_LTIMER", 69, "IEC_SCOUNTER",
            70, "IEC_DCOUNTER", 71, "IEC_LCOUNTER", 72, "IEC_UCOUNTER", 73, "IEC_USCOUNTER", 74, "IEC_UDCOUNTER",
            75, "IEC_ULCOUNTER", 96, "Remote", 97, "ErrorStruct", 98, "NREF", 101, "CREF", 128, "AOM_IDENT",
            129, "EVENT_ANY", 130, "EVENT_ATT", 134, "EVENT_HWINT", 144, "HW_ANY", 145, "HW_IOSYSTEM",
            146, "HW_DPMASTER", 147, "HW_DEVICE", 148, "HW_DPSLAVE", 149, "HW_IO", 150, "HW_MODULE",
            151, "HW_SUBMODULE", 152, "HW_HSC", 153, "HW_PWM", 154, "HW_PTO", 155, "HW_INTERFACE", 156, "HW_IEPORT",
            160, "OB_ANY", 161, "OB_DELAY", 162, "OB_TOD", 163, "OB_CYCLIC", 164, "OB_ATT", 168, "CONN_ANY",
            169, "CONN_PRG", 170, "CONN_OUC", 171, "CONN_R_ID", 173, "PORT", 174, "RTM", 175, "PIP", 192, "OB_PCYCLE",
            193, "OB_HWINT", 195, "OB_DIAG", 196, "OB_TIMEERROR", 197, "OB_STARTUP",
            200, "OPC_UA_LocalizedTextEncodingMask", 201, "OPC_UA_ByteStringActualLength", 208, "DB_ANY",
            209, "DB_WWW", 210, "DB_DYN"};
        for (int i = 0; i < names.Length; i += 2) {
            SOFTDATATYPE[(int) names[i]] = (string) names[i + 1];
        }
    }

    /// <summary>One variable of a block interface.</summary>
    public sealed record Member(string Name, string DataType, long Lid, long Offset, long Rid, string Section, List<Member> Fields, long Id, string ReferencedType) {

        /// <summary>The type of this member or of each element of this array, without bounds or quotes.</summary>
        public string ElementType() {
            System.Text.RegularExpressions.Match prefix = ARRAY_PREFIX.Match(DataType);
            string rest = prefix.Success && prefix.Index == 0 ? DataType.JSubstring(prefix.Length) : DataType;
            return Strip(rest, '"');
        }

        /// <summary>The UDT, FB or library type this member (or each element) is declared with, or null.</summary>
        public string TypedBlock() {
            if (ReferencedType != null && ReferencedType.Length != 0) {
                return ReferencedType;
            }
            System.Text.RegularExpressions.Match matched = FullMatch(TYPE_BLOCK, DataType);
            return matched.Success ? matched.Groups[1].Value : null;
        }
    }

    private static string Strip(string text, char c) {
        int start = 0;
        int end = text.Length;
        while (start < end && text[start] == c) {
            start++;
        }
        while (end > start && text[end - 1] == c) {
            end--;
        }
        return text.JSubstring(start, end);
    }

    // --- XML helpers with ElementTree's semantics ----------------------------------------------

    /// <summary>Whether the whole text matches the pattern.</summary>
    private static System.Text.RegularExpressions.Match FullMatch(System.Text.RegularExpressions.Regex regex, string text) {
        return System.Text.RegularExpressions.Regex.Match(text, "\\A(?:" + regex + ")\\z");
    }

    /// <summary>The element and its descendants named <c>tag</c>, in document order (ElementTree <c>iter</c>).</summary>
    internal static List<XmlElement> Iter(XmlElement element, string tag) {
        List<XmlElement> output = new();
        if (element.Name.Equals(tag)) {
            output.Add(element);
        }
        foreach (XmlNode node in element.GetElementsByTagName(tag)) {
            output.Add((XmlElement) node);
        }
        return output;
    }

    /// <summary>The child elements named <c>tag</c> (any name for null).</summary>
    internal static List<XmlElement> Children(XmlElement element, string? tag) {
        List<XmlElement> output = new();
        for (XmlNode? node = element.FirstChild; node != null; node = node.NextSibling) {
            if (node is XmlElement child && (tag == null || child.Name.Equals(tag))) {
                output.Add(child);
            }
        }
        return output;
    }

    /// <summary>The elements a child path such as <c>Payload/Root/Member</c> selects (ElementTree <c>findall</c>).</summary>
    internal static List<XmlElement> Findall(XmlElement element, string path) {
        List<XmlElement> current = J.ListOf(element);
        foreach (string step in path.Split('/')) {
            List<XmlElement> next = new();
            foreach (XmlElement e in current) {
                next.AddRange(Children(e, step));
            }
            current = next;
        }
        return current;
    }

    internal static XmlElement? Find(XmlElement element, string path) {
        List<XmlElement> found = Findall(element, path);
        return found.Count == 0 ? null : found[0];
    }

    /// <summary>An attribute, or null when absent (ElementTree <c>get</c>).</summary>
    internal static string? Get(XmlElement element, string name) {
        return element.HasAttribute(name) ? element.GetAttribute(name) : null;
    }

    internal static string Get(XmlElement element, string name, string fallback) {
        return element.HasAttribute(name) ? element.GetAttribute(name) : fallback;
    }

    /// <summary>ElementTree's <c>text</c>: the text before the first child element, or null when there is none.</summary>
    internal static string? Text(XmlElement element) {
        StringBuilder output = new StringBuilder();
        for (XmlNode? node = element.FirstChild; node != null; node = node.NextSibling) {
            if (node.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace) {
                output.Append(node.Value);
            } else if (node.NodeType == XmlNodeType.Element) {
                break;
            }
        }
        return output.Length == 0 ? null : output.ToString();
    }

    private static bool PyAsciiSpace(char c) {
        return c == ' ' || c == '\t' || c == '\n' || c == '\r' || c == 0x0b || c == 0x0c || (c >= 0x1c && c <= 0x1f);
    }

    /// <summary>
    /// Python's <c>int(text, radix)</c> for radix 10 or 16 (a <c>0x</c> prefix allowed in 16),
    /// with single underscores between digits; null where Python raises, and for any character
    /// outside ASCII (s7commplus-lean <c>pyInt</c>).
    /// </summary>
    internal static System.Numerics.BigInteger? PyBigInt(string text, int radix) {
        int b = 0;
        int e = text.Length;
        for (int i = 0; i < e; i++) {
            if (text[i] >= 0x80) {
                return null;
            }
        }
        while (b < e && PyAsciiSpace(text[b])) {
            b++;
        }
        while (e > b && PyAsciiSpace(text[e - 1])) {
            e--;
        }
        bool negative = false;
        if (b < e && (text[b] == '-' || text[b] == '+')) {
            negative = text[b] == '-';
            b++;
        }
        if (radix == 16 && e - b >= 2 && text[b] == '0' && (text[b + 1] == 'x' || text[b + 1] == 'X')) {
            b += 2;
            if (b < e && text[b] == '_') {
                b++;
            }
        }
        if (b == e) {
            return null;
        }
        StringBuilder digits = new StringBuilder();
        for (int i = b; i < e; i++) {
            char c = text[i];
            if (c == '_' && i > b && i + 1 < e && text[i + 1] != '_') {
                continue;
            }
            if (J.Digit(c, radix) < 0) {
                return null;
            }
            digits.Append(c);
        }
        System.Numerics.BigInteger value = System.Numerics.BigInteger.Zero;
        foreach (char c in digits.ToString()) {
            value = value * radix + J.Digit(c, radix);
        }
        return negative ? -value : value;
    }

    /// <summary><c>PyBigInt</c> as a long.</summary>
    internal static long PyInt(string text, int radix) {
        System.Numerics.BigInteger? value = PyBigInt(text, radix);
        if (value == null || value.Value < long.MinValue || value.Value > long.MaxValue) {
            throw new S7CommPlusException("Invalid number in a block interface: " + text);
        }
        return (long) value.Value;
    }

    // --- Parsing -------------------------------------------------------------------------------

    /// <summary>Caps how far one interface may expand: total members and nesting depth.</summary>
    private sealed class Limits {
        internal int maxMembers;
        internal int maxDepth;
        internal int used;

        internal Limits(int maxMembers, int maxDepth) {
            this.maxMembers = maxMembers;
            this.maxDepth = maxDepth;
        }

        internal void TakeMember() {
            if (used == maxMembers) {
                throw new S7CommPlusException("Block interface expands to more than " + maxMembers + " members");
            }
            used++;
        }

        internal void CheckDepth(HashSet<XmlElement> path) {
            if (path.Size() >= maxDepth) {
                throw new S7CommPlusException("Block interface nests deeper than " + maxDepth + " levels");
            }
        }
    }

    /// <summary>Parses a decompressed <c>&lt;BlockInterface&gt;</c> document, up to 250000 members and 64 levels.</summary>
    public static BlockInterface FromXml(string xml) {
        return FromXml(xml, 250_000, 64);
    }

    /// <summary>
    /// Parses a decompressed <c>&lt;BlockInterface&gt;</c> document (s7commplus
    /// <c>BlockInterface.from_xml</c>).
    /// </summary>
    public static BlockInterface FromXml(string xml, int maxMembers, int maxDepth) {
        XmlElement root;
        try {
            root = Blobs.ParseXml(xml).DocumentElement!;
        } catch (S7CommPlusException e) {
            throw new S7CommPlusException("Block interface XML is not well-formed: " + e.Message, e);
        }
        HashSet<string> References = new();
        foreach (XmlElement part in Iter(root, "Part")) {
            References.Add(Get(part, "Block", ""));
        }
        foreach (XmlElement external in Iter(root, "ExternalType")) {
            References.Add(Get(external, "Name", ""));
        }
        foreach (XmlElement member in Iter(root, "Member")) {
            System.Text.RegularExpressions.Match matched = FullMatch(TYPE_BLOCK, Get(member, "Type", ""));
            if (matched.Success) {
                References.Add(matched.Groups[1].Value);
            }
        }
        XmlElement primary = Find(root, "Part"); // the block's own source
        if (primary != null) {
            References.Remove(Get(primary, "Block", ""));
        }
        References.Remove("");

        string Source = null;
        string Kind = null;
        if (primary != null && "Values".Equals(Get(primary, "Kind"))) {
            // A DB declared of another type embeds it below its Values part
            primary = Find(primary, "SubParts/Part");
            if (primary != null) {
                Source = Get(primary, "Block");
                if (Source != null && Source.IsEmpty()) {
                    Source = null;
                }
                if (Source != null) {
                    string partKind = Get(primary, "Kind");
                    if (SOURCE_KINDS.Contains(partKind)) {
                        Kind = partKind;
                        References.Remove(Source);
                    } else {
                        if (partKind != null && partKind.Length != 0) {
                            LOG.Warning("Values part embeds " + Source + " of unknown kind " + partKind
                                    + "; it is not taken as a source");
                        }
                        Source = null;
                    }
                }
            }
        }
        List<Member> Members = primary == null ? []
                : ParseSourcePart(primary, "", new HashSet<XmlElement>(ReferenceEqualityComparer.Instance), new Limits(maxMembers, maxDepth));
        return new BlockInterface(Members, Source, References, Kind);
    }

    /// <summary>
    /// The interface among the decompressed documents of a block: the first interface dictionary
    /// present (<c>DebugInfo IntfDesc</c>, then <c>IntfDesc</c>); none gives an empty interface.
    /// </summary>
    public static BlockInterface FromStreams(List<Blobs.PresetStream> streams) {
        foreach (string Kind in INTFDESC_KINDS) {
            foreach (Blobs.PresetStream stream in streams) {
                if (stream.Preset.Kind.Equals(Kind)) {
                    return FromXml(stream.Text);
                }
            }
        }
        return new BlockInterface([], null, [], null);
    }

    /// <summary>
    /// The <c>IntfDescTag</c> documents of a process area as an interface whose members are its
    /// tags, each with its LID as id; a tag typed with a UDT quotes it.
    /// </summary>
    public static BlockInterface FromTagXml(List<string> xmlTexts) {
        List<Member> tags = new();
        foreach (string xml in xmlTexts) {
            XmlElement root;
            try {
                root = Blobs.ParseXml(xml).DocumentElement!;
            } catch (S7CommPlusException e) {
                throw new S7CommPlusException("Tag interface XML is not well-formed: " + e.Message, e);
            }
            foreach (XmlElement ident in Iter(root, "Ident")) {
                string name = Get(ident, "Name");
                string lid = Get(ident, "LID", "");
                if (name == null || name.IsEmpty() || lid.IsEmpty() || !lid.All(char.IsAsciiDigit)) {
                    continue;
                }
                XmlElement udtElement = Find(ident, "UserDataType");
                string udt = udtElement == null ? null : Text(udtElement);
                long id = PyInt(lid, 10);
                tags.Add(new Member(name, udt != null ? "\"" + udt + "\"" : "", id, 0, 0, "", [], id, null));
            }
        }
        HashSet<string> References = new();
        foreach (Member tag in tags) {
            if (tag.DataType.Length != 0) {
                References.Add(tag.ElementType());
            }
        }
        return new BlockInterface(tags, null, References, null);
    }

    private static string MemberType(XmlElement member, XmlElement target) {
        string isExplicit = Get(member, "Type");
        if (isExplicit != null && isExplicit.Length != 0) {
            return isExplicit;
        }
        if (target != null && "Structure".Equals(Get(target, "Kind"))) {
            return "Struct";
        }
        string text = Get(member, "RID", "0");
        long rid;
        try {
            rid = PyInt(text.IsEmpty() ? "0" : text, 16);
        } catch (S7CommPlusException) {
            return "";
        }
        if ((rid & 0xffff0000L) == 0x02000000L) {
            string name = SOFTDATATYPE.Get((int) (rid & 0xffff));
            return name != null ? name : "SoftType#" + (rid & 0xffff);
        }
        return J.Format("0x%08X", rid);
    }

    private static List<Member> ParseSourcePart(XmlElement part, string section, HashSet<XmlElement> seen, Limits limits) {
        XmlElement subEl = Find(part, "SubParts");
        List<XmlElement> subparts = subEl != null ? Children(subEl, null) : [];
        // Flat DB/UDT: the variables are direct <Member> children of <Payload><Root>
        List<Member> Members = new(BuildMembers(Findall(part, "Payload/Root"), section, subparts, seen, limits));
        // FB, FC and OB: Root holds one header per section
        HashSet<XmlElement> read = new HashSet<XmlElement>(ReferenceEqualityComparer.Instance);
        foreach (XmlElement header in Findall(part, "Payload/Root/Member")) {
            if (header.HasAttribute("RID")) {
                continue;
            }
            Members.AddAll(BuildMembers(J.ListOf(header), Get(header, "Name", ""), subparts, seen, limits));
            XmlElement target = Subpart(header, subparts, seen);
            string Kind = target == null ? "" : Get(target, "Kind", "");
            if (target != null && !read.Contains(target) && Kind.JEndsWith("Section")) {
                read.Add(target);
                Members.AddAll(BuildMembers(Findall(target, "Payload/Member"), Kind.JSubstring(0, Kind.Length - 7), subparts,
                        seen, limits));
            }
        }
        // a section part no header selects is still read, after the declared ones
        foreach (XmlElement sp in subparts) {
            string Kind = Get(sp, "Kind", "");
            if (!read.Contains(sp) && Kind.JEndsWith("Section")) {
                Members.AddAll(BuildMembers(Findall(sp, "Payload/Member"), Kind.JSubstring(0, Kind.Length - 7), subparts, seen,
                        limits));
            }
        }
        return Members;
    }

    private static List<Member> BuildMembers(List<XmlElement> containers, string section, List<XmlElement> subparts,
            HashSet<XmlElement> seen, Limits limits) {
        List<Member> output = new();
        foreach (XmlElement container in containers) {
            foreach (XmlElement m in Children(container, "Member")) {
                if (m.HasAttribute("RID")) {
                    output.Add(BuildMember(m, section, subparts, seen, limits));
                }
            }
        }
        return output;
    }

    private static Member BuildMember(XmlElement m, string section, List<XmlElement> subparts, HashSet<XmlElement> seen, Limits limits) {
        limits.TakeMember();
        XmlElement target = Subpart(m, subparts, seen);
        string ridText = Get(m, "RID", "0");
        string referenced = null;
        if (target != null && Get(target, "Kind", "").IsEmpty()) {
            referenced = Get(target, "Block", "");
            if (referenced.IsEmpty()) {
                referenced = null;
            }
        }
        return new Member(Get(m, "Name", ""), MemberType(m, target), PyInt(Get(m, "LID", "0"), 10),
                PyInt(Get(m, "StdO", "0"), 10), PyInt(ridText.IsEmpty() ? "0" : ridText, 16), section,
                MemberFields(target, section, subparts, seen, limits), PyInt(Get(m, "ID", "0"), 10), referenced);
    }

    private static XmlElement Subpart(XmlElement m, List<XmlElement> subparts, HashSet<XmlElement> seen) {
        long index = PyInt(Get(m, "SubPartIndex", "-1"), 10);
        if (index < 0 || index >= subparts.Size() || seen.Contains(subparts.Get((int) index))) {
            return null;
        }
        return subparts.Get((int) index);
    }

    private static List<Member> MemberFields(XmlElement target, string section, List<XmlElement> subparts, HashSet<XmlElement> seen,
            Limits limits) {
        if (target == null) {
            return [];
        }
        limits.CheckDepth(seen);
        string Kind = Get(target, "Kind", "");
        HashSet<XmlElement> deeper = new HashSet<XmlElement>(ReferenceEqualityComparer.Instance);
        deeper.AddAll(seen);
        deeper.Add(target);
        if (Kind.JEndsWith("Source")) {
            return ParseSourcePart(target, section, deeper, limits);
        }
        if (Kind.Equals("Structure")) {
            return BuildMembers(Findall(target, "Payload/Member"), section, subparts, deeper, limits);
        }
        return [];
    }

    // --- Id paths ------------------------------------------------------------------------------

    /// <summary>Finds a member by id in a list, indexing each list once (the first member with an id wins).</summary>
    internal sealed class IdIndex {
        private readonly Dictionary<List<Member>, Dictionary<long, Member>> indexes = new(ReferenceEqualityComparer.Instance);

        internal Member Find(List<Member> Members, long id) {
            Dictionary<long, Member> index = indexes.ComputeIfAbsent(Members, list => {
                Dictionary<long, Member> built = new();
                foreach (Member member in list) {
                    built.PutIfAbsent(member.Id, member);
                }
                return built;
            });
            return index.Get(id);
        }
    }

    /// <summary>
    /// The dotted member name a <c>LineComm</c> id path such as <c>"60:51[2]"</c> refers to, or
    /// null when a segment is malformed or names no member (s7commplus <c>resolve_id_path</c>). A
    /// member whose type the interface did not embed continues in <c>types</c>, by its referenced
    /// type or element type.
    /// </summary>
    public static string ResolveIdPath(List<Member> Members, string idPath, Dictionary<string, List<Member>> types) {
        return ResolveIdPath(Members, idPath, types, new IdIndex());
    }

    internal static string ResolveIdPath(List<Member> Members, string idPath, Dictionary<string, List<Member>> types, IdIndex index) {
        List<string> names = new();
        List<Member> current = Members;
        foreach (string segment in idPath.JSplit(":", -1)) {
            System.Text.RegularExpressions.Match matched = FullMatch(ID_PATH_SEGMENT, segment);
            if (!matched.Success) {
                return null;
            }
            long memberId = J.ParseLong(matched.Groups[1].Value);
            Member entry = memberId != 0 ? index.Find(current, memberId) : null; // 0 names no member
            if (entry == null) {
                return null;
            }
            System.Text.RegularExpressions.Match prefix = ARRAY_PREFIX.Match(entry.DataType);
            bool isArray = prefix.Success && prefix.Index == 0;
            int dimensions = isArray ? Count(prefix.Value, ',') + 1 : 0;
            string elementIndex = matched.Groups[2].Success ? matched.Groups[2].Value : "";
            if (elementIndex.Length != 0 && Count(elementIndex, ',') + 1 != dimensions) {
                return null;
            }
            names.Add(entry.Name + elementIndex);
            string rest = entry.DataType.JSubstring(isArray ? prefix.Length : 0);
            if (entry.Fields.Count != 0 || rest.Equals("Struct")) {
                current = entry.Fields;
            } else {
                string type = entry.ReferencedType != null && entry.ReferencedType.Length != 0 ? entry.ReferencedType
                        : entry.ElementType();
                current = types == null ? [] : types.GetOrDefault(type, []);
            }
        }
        return string.Join(".", names);
    }

    private static int Count(string text, char c) {
        int n = 0;
        for (int i = 0; i < text.Length; i++) {
            n += text[i] == c ? 1 : 0;
        }
        return n;
    }
}
