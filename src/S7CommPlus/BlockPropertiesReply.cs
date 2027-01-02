using System.Xml;
using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>
/// The properties TIA Portal shows for a block (sizes, times, title, comment, header and, for a
/// data block, its kind), decoded from an EXPLORE of the block's RID: a port of s7commplus
/// <c>block_properties</c>. A field is null when the PLC did not send its attribute or sent it
/// in a form not seen before. Times are nanoseconds since 1970-01-01 UTC, as the PLC counts them.
///
/// Verified by s7commplus on S7-1500 only (FW V1.8 without TLS, FW V2.9 and V3.0 over TLS);
/// this port is checked against s7commplus on replies captured from a CPU 1512SP F-1 PN FW V1.8.4
/// and against the emulator.
/// </summary>
internal sealed record BlockPropertiesReply(string Name, long? Number, long? Language, long? LoadMemory, long? WorkMemory, long? BlockModifiedNs, long? InterfaceModifiedNs, long? DataModifiedNs, long? LastLoadedNs, Dictionary<string, string> Title, Dictionary<string, string> Comment, string Author, string Family, string UserDefinedId, string Version, string BlockType, string DbKind, string DbTypeName, long? DbTypeNumber, string DatablockType, long? TypeInfoRid, bool IsFailsafe = false) {

    private static readonly Logger LOG = Logger.GetLogger(typeof(BlockPropertiesReply));


    internal const long BLOCK_BLOCK_LANGUAGE = 2523;
    internal const long BLOCK_LOAD_MEMORY = 2454;
    internal const long BLOCK_WORK_MEMORY = 2451;
    internal const long BLOCK_CODE_MODIFIED = 2453;
    internal const long BLOCK_INTERFACE_MODIFIED = 2543;
    internal const long BLOCK_DATA_MODIFIED = 2529;
    internal const long BLOCK_LAST_LOADED = 8067;
    internal const long AS_OBJECT_ES_TITLE = 4287;
    internal const long AS_OBJECT_ES_COMMENT = 4288;
    internal const long BLOCK_IDENT_ES = 2449;
    internal const long DB_TYPE_INFO_RID = 7833;

    /// <summary>The attributes <c>GetBlockPropertiesAsync</c> asks for (s7commplus <c>BLOCK_PROPERTY_ATTRIBUTES</c>).</summary>
    public static readonly List<long> ATTRIBUTES = J.ListOf(Protocol.Ids.OBJECT_VARIABLE_TYPE_NAME,
            Protocol.Ids.BLOCK_BLOCK_NUMBER, BLOCK_BLOCK_LANGUAGE, BLOCK_LOAD_MEMORY, BLOCK_WORK_MEMORY,
            BLOCK_CODE_MODIFIED, BLOCK_INTERFACE_MODIFIED, BLOCK_DATA_MODIFIED, BLOCK_LAST_LOADED, AS_OBJECT_ES_TITLE,
            AS_OBJECT_ES_COMMENT, BLOCK_IDENT_ES, DB_TYPE_INFO_RID);

    /// <summary>The block type of each ClassId seen for a block object.</summary>
    internal static readonly Dictionary<long, string> BLOCK_TYPES = new() {
        [Protocol.Ids.DB_CLASS_RID] = "DB", [Protocol.Ids.TECHNOLOGY_OBJECT_CLASS_RID] = "DB", [2578L] = "FB", [2579L] = "FC",
        [2640L] = "OB", // a cyclic-interrupt OB, unverified
        [2647L] = "OB", // a program-cycle OB
        [4637L] = "OB", [4639L] = "OB", // MC_Servo and MC_Interpolator
    };

    /// <summary>The flag of the class of a block of a safety program.</summary>
    internal const long FAILSAFE_CLASS_FLAG = 0x40000000L;

    /// <summary>
    /// The type of a block, or null for an object that is none. A system function block or function has the class of an
    /// FB or FC and a RelationId in an area of its own.
    /// </summary>
    internal static string BlockTypeOf(long classId, long rid) {
        string type = BLOCK_TYPES.Get(classId);
        bool system = type == "FB" && rid >>> 16 == 0x8a20 || type == "FC" && rid >>> 16 == 0x8a21;
        return system ? "S" + type : type;
    }

    // Language tags of the Windows LCIDs a TIA project is most likely to use ([MS-LCID]).
    private static readonly Dictionary<int, string> LANGUAGE_TAGS = new();
    private static readonly Dictionary<int, string> LANGUAGES = new();

    static BlockPropertiesReply() {
        object[] tags = {1028, "zh-TW", 1029, "cs-CZ", 1030, "da-DK", 1031, "de-DE", 1032, "el-GR", 1033, "en-US",
            1034, "es-ES", 1035, "fi-FI", 1036, "fr-FR", 1038, "hu-HU", 1040, "it-IT", 1041, "ja-JP", 1042, "ko-KR",
            1043, "nl-NL", 1044, "nb-NO", 1045, "pl-PL", 1046, "pt-BR", 1048, "ro-RO", 1049, "ru-RU", 1051, "sk-SK",
            1053, "sv-SE", 1055, "tr-TR", 1060, "sl-SI", 2052, "zh-CN", 2057, "en-GB", 2067, "nl-BE", 2070, "pt-PT",
            3082, "es-ES"};
        for (int i = 0; i < tags.Length; i += 2) {
            LANGUAGE_TAGS[(int) tags[i]] = (string) tags[i + 1];
        }
        // s7commplus protocol.BlockLanguage
        object[] languages = {0, "UNDEF", 1, "STL", 2, "LAD", 3, "FBD", 4, "SCL", 5, "DB", 6, "GRAPH", 7, "SDB",
            8, "CPU_DB", 17, "CPU_SDB", 21, "C_FOR_S7", 22, "HIGRAPH", 23, "CFC", 24, "SFC", 29, "S7_PDIAG", 31, "RSE",
            32, "F_STL", 33, "F_LAD", 34, "F_FBD", 35, "F_DB", 36, "F_CALL", 37, "TECHNO_DB", 38, "F_LAD_LIB",
            39, "F_FDB_LIB", 41, "CLASSIC_ENCRYPTION", 50, "FCP", 100, "LAD_IEC", 101, "FBD_IEC", 102, "FLD",
            201, "MOTION_DB", 300, "GRAPH_ACTIONS", 301, "GRAPH_SEQUENCE", 303, "GRAPH_ADDINFOS", 310, "GRAPH_PLUS",
            400, "MC7PLUS"};
        for (int i = 0; i < languages.Length; i += 2) {
            LANGUAGES[(int) languages[i]] = (string) languages[i + 1];
        }
    }

    /// <summary>The language tag of a Windows LCID (<c>en-US</c> for 1033), or the LCID in decimal.</summary>
    public static string LanguageTag(long lcid) {
        string tag = lcid >= int.MinValue && lcid <= int.MaxValue ? LANGUAGE_TAGS.Get((int) lcid) : null;
        return tag != null ? tag : J.LongToString(lcid);
    }

    /// <summary>The name of a block language code (<c>DB</c> for 5), or <c>"language N"</c>.</summary>
    public static string LanguageName(long code) {
        string Name = code >= 0 && code <= int.MaxValue ? LANGUAGES.Get((int) code) : null;
        return Name != null ? Name : "language " + code;
    }

    /// <summary>The name of <c>.Language</c>, or null when the PLC did not send it.</summary>
    public string LanguageName() {
        return Language == null ? null : LanguageName(Language.Value);
    }

    private static DateTimeOffset? Instant(long? ns) {
        return ns == null ? null : DateTimeOffset.UnixEpoch.AddTicks(ns.Value / 100);
    }

    /// <summary><c>.BlockModifiedNs</c> as an instant.</summary>
    public DateTimeOffset? BlockModified() {
        return Instant(BlockModifiedNs);
    }

    /// <summary><c>.InterfaceModifiedNs</c> as an instant.</summary>
    public DateTimeOffset? InterfaceModified() {
        return Instant(InterfaceModifiedNs);
    }

    /// <summary><c>.DataModifiedNs</c> as an instant.</summary>
    public DateTimeOffset? DataModified() {
        return Instant(DataModifiedNs);
    }

    /// <summary><c>.LastLoadedNs</c> as an instant.</summary>
    public DateTimeOffset? LastLoaded() {
        return Instant(LastLoadedNs);
    }

    // --- Parsing -------------------------------------------------------------------------------

    /// <summary>Where an attribute's PValue starts, and its header.</summary>
    private sealed record Found(int Flags, int Datatype, int Offset) {}

    private sealed record ObjectAttributes(long ClassId, long ClassFlags, Dictionary<long, Found> Attributes) {}

    private const int SCALAR = 0x00;
    private const int SPARSE = 0x40;

    private static int ArrayKind(int flags) {
        int kind = flags & 0x70;
        return kind == 0x00 || kind == 0x10 || kind == 0x20 || kind == 0x40 ? kind : -1;
    }

    private static readonly List<int> DECODABLE = J.ListOf(DataType.NULL, DataType.BOOL, DataType.USINT, DataType.BYTE,
            DataType.SINT, DataType.UINT, DataType.WORD, DataType.INT, DataType.UDINT, DataType.DWORD, DataType.DINT,
            DataType.REAL, DataType.LREAL, DataType.ULINT, DataType.LWORD, DataType.LINT, DataType.TIMESTAMP,
            DataType.TIMESPAN, DataType.RID, DataType.AID, DataType.BLOB, DataType.WSTRING, DataType.S7STRING,
            DataType.STRUCT);

    private static bool Decodable(int flags, int datatype) {
        int kind = ArrayKind(flags);
        if (kind < 0) {
            return false;
        }
        if (kind == SPARSE) {
            return datatype == DataType.BLOB || datatype == DataType.WSTRING;
        }
        return DECODABLE.Contains(datatype);
    }

    /// <summary>
    /// Decodes the reply to an EXPLORE of a block's RID that asked for <c>.ATTRIBUTES</c>. Only
    /// the attributes of the object <c>relationId</c> are read, not those of objects inside it.
    /// </summary>
    public static BlockPropertiesReply Parse(byte[] reply, long relationId) {
        ObjectAttributes obj = FindObjectAttributes(reply, relationId);
        Dictionary<long, Found> a = obj.Attributes;
        XmlDocument? identEs = ParseIdentEs(reply, a.Get(BLOCK_IDENT_ES));
        string BlockType = BlockTypeOf(obj.ClassId, relationId);
        long? Number = Unsigned(reply, a.Get(Protocol.Ids.BLOCK_BLOCK_NUMBER));
        long? TypeInfoRid = Rid(reply, a.Get(DB_TYPE_INFO_RID));
        IdentEs details = DecodeIdentEs(identEs, BlockType, TypeInfoRid, Number);
        return new BlockPropertiesReply(
                ReadName(reply, a.Get(Protocol.Ids.OBJECT_VARIABLE_TYPE_NAME)),
                Number,
                Unsigned(reply, a.Get(BLOCK_BLOCK_LANGUAGE)),
                Unsigned(reply, a.Get(BLOCK_LOAD_MEMORY)),
                Unsigned(reply, a.Get(BLOCK_WORK_MEMORY)),
                Nanoseconds(reply, a.Get(BLOCK_CODE_MODIFIED)),
                Nanoseconds(reply, a.Get(BLOCK_INTERFACE_MODIFIED)),
                Nanoseconds(reply, a.Get(BLOCK_DATA_MODIFIED)),
                Nanoseconds(reply, a.Get(BLOCK_LAST_LOADED)),
                Texts(reply, a.Get(AS_OBJECT_ES_TITLE)),
                Texts(reply, a.Get(AS_OBJECT_ES_COMMENT)),
                details.Author,
                details.Family,
                details.UserDefinedId,
                details.Version,
                BlockType,
                details.DbKind,
                details.DbTypeName,
                details.DbTypeNumber,
                details.DatablockType,
                TypeInfoRid,
                (obj.ClassFlags & FAILSAFE_CLASS_FLAG) != 0);
    }

    internal static string DatablockKind(Dictionary<string, string> datablock, long? TypeInfoRid, long? Number) {
        string type = datablock.Get("type");
        if (type != null) {
            string oftype = datablock.Get("oftype");
            if (type.Equals("SharedDB")) {
                return "global";
            }
            if (type.Equals("IDBofFB") && "FB".Equals(oftype)) {
                return "instance";
            }
            if (type.Equals("DBOfType") && "UDT".Equals(oftype)) {
                return "udt";
            }
            if (type.Equals("IDBofFBT") && "FBT".Equals(oftype)) {
                return "technology_object";
            }
            return "unknown";
        }
        if (TypeInfoRid == null) {
            return "unknown";
        }
        long area = TypeInfoRid.Value >>> 16;
        if (area == 0x9200 && Number != null && (TypeInfoRid.Value & 0xffff) == Number) {
            return "global";
        }
        if (area == 0x9300 || area == 0x0205) { // 0x0205: instance DBs of system FBs, such as the F-runtime's
            return "instance";
        }
        if (area == 0x91fd || area == 0x91ff) {
            return "udt";
        }
        if (area == 0x0204) { // a SpeedAxis, the only technology object seen
            return "technology_object";
        }
        return "unknown";
    }

    /// <summary>Python's <c>int(text)</c>, or null where it raises or the number does not fit a <c>long</c>.</summary>
    private static long? ParseLong(string text) {
        System.Numerics.BigInteger? value = text == null ? null : BlockInterface.PyBigInt(text, 10);
        return value == null || value.Value < long.MinValue || value.Value > long.MaxValue ? null : (long) value.Value;
    }

    /// <summary>
    /// What an IdentES document says of a block: its header (author, family, user-defined id,
    /// version) and, for a data block, the DatablockType type, the kind, and the FB or UDT name and
    /// number. The document is null when the block has none.
    /// </summary>
    internal sealed record IdentEs(string Author, string Family, string UserDefinedId, string Version, string DatablockType, string DbKind, string DbTypeName, long? DbTypeNumber) {}

    internal static IdentEs DecodeIdentEs(XmlDocument? identEs, string BlockType, long? TypeInfoRid, long? Number) {
        Dictionary<string, string> header = ElementAttributes(identEs, "HeaderData");
        string DbKind = null;
        string DbTypeName = null;
        long? DbTypeNumber = null;
        string DatablockType = null;
        if ("DB".Equals(BlockType)) {
            Dictionary<string, string> datablock = ElementAttributes(identEs, "DatablockType");
            DatablockType = datablock.Get("type");
            DbKind = DatablockKind(datablock, TypeInfoRid, Number);
            if (DbKind.Equals("instance") || DbKind.Equals("udt")) {
                DbTypeName = datablock.Get("ofname");
                DbTypeNumber = ParseLong(datablock.Get("ofnumber"));
            }
        }
        return new IdentEs(header.Get("Author"), header.Get("Family"), header.Get("Name"), header.Get("Version"),
                DatablockType, DbKind, DbTypeName, DbTypeNumber);
    }

    private static int Find(byte[] data, byte[] needle, int from) {
        int start = Math.Max(from, 0);
        if (start > data.Length) {
            return -1;
        }
        int found = data.AsSpan(start).IndexOf(needle);
        return found < 0 ? -1 : start + found;
    }

    private static ObjectAttributes FindObjectAttributes(byte[] reply, long relationId) {
        int offset;
        try {
            offset = Vlq.DecodeUInt64(reply, 0).Consumed;
        } catch (Exception e) when (e is not S7CommPlusException) {
            throw new S7CommPlusException("EXPLORE reply is truncated: " + e.Message, e);
        }
        // A header byte can be 0xA1 too, so look for the object start together with the RID
        byte[] needle = {(byte) Protocol.Element.START_OF_OBJECT, (byte) (relationId >>> 24), (byte) (relationId >>> 16),
            (byte) (relationId >>> 8), (byte) relationId};
        int start = Find(reply, needle, offset);
        if (start < 0) {
            throw new S7CommPlusException(J.Format("EXPLORE reply holds no object 0x%08X", relationId));
        }
        Dictionary<long, Found> attributes = new();
        try {
            offset = start + 5;
            Vlq.Decoded classId = Vlq.DecodeUInt32(reply, offset);
            offset += classId.Consumed;
            Vlq.Decoded classFlags = Vlq.DecodeUInt32(reply, offset);
            offset += classFlags.Consumed;
            offset += Vlq.DecodeUInt32(reply, offset).Consumed; // AttributeId
            while (true) {
                if (offset >= reply.Length) {
                    throw new S7CommPlusException(J.Format("EXPLORE reply ends inside object 0x%08X", relationId));
                }
                int tag = reply[offset] & 0xff;
                if (tag == Protocol.Element.TERMINATING_OBJECT) {
                    return new ObjectAttributes(classId.Value, classFlags.Value, attributes);
                }
                if (tag == Protocol.Element.ATTRIBUTE) {
                    Vlq.Decoded attribute = Vlq.DecodeUInt32(reply, offset + 1);
                    offset += 1 + attribute.Consumed;
                    if (offset + 2 > reply.Length) {
                        throw new S7CommPlusException("EXPLORE reply ends inside attribute " + attribute.Value);
                    }
                    int flags = reply[offset] & 0xff;
                    int datatype = reply[offset + 1] & 0xff;
                    if (!Decodable(flags, datatype)) {
                        // where this value ends is unknown, so the rest of the object is lost
                        LOG.Warning(J.Format(
                                "Block properties of 0x%08X are partial: attribute %d has flags 0x%02X and datatype 0x%02X",
                                relationId, attribute.Value, flags, datatype));
                        return new ObjectAttributes(classId.Value, classFlags.Value, attributes);
                    }
                    RawValues.Decoded value;
                    try {
                        value = RawValues.Decode(reply, offset);
                    } catch (DecodeException e) {
                        throw new S7CommPlusException("EXPLORE reply ends inside attribute " + attribute.Value, e);
                    }
                    attributes.PutIfAbsent(attribute.Value, new Found(flags, datatype, offset));
                    offset += value.Consumed;
                } else if (tag == Protocol.Element.RELATION) {
                    // a relation id and its target RID, which may hold any byte
                    offset += 1 + Vlq.DecodeUInt32(reply, offset + 1).Consumed + 4;
                } else if (tag == Protocol.Element.START_OF_OBJECT) {
                    try {
                        offset = TypeInfoTree.SkipObject(reply, offset);
                    } catch (DecodeException e) {
                        // an object inside the block that cannot be read hides the rest of the block
                        LOG.Warning(J.Format("Block properties of 0x%08X are partial: an object inside it is unreadable: %s",
                                relationId, e.Message));
                        return new ObjectAttributes(classId.Value, classFlags.Value, attributes);
                    }
                } else {
                    offset++; // an element this parser does not read
                }
            }
        } catch (Exception e) when (e is not S7CommPlusException) {
            throw new S7CommPlusException("EXPLORE reply is truncated or malformed: " + e.Message, e);
        }
    }

    private static byte[]? Value(byte[] reply, Found? found, params int[] datatypes) {
        if (found == null || ArrayKind(found.Flags) != SCALAR) {
            return null;
        }
        foreach (int datatype in datatypes) {
            if (found.Datatype == datatype) {
                try {
                    return RawValues.Decode(reply, found.Offset).Bytes;
                } catch (DecodeException) {
                    return null; // the walk decoded it already
                }
            }
        }
        LOG.Fine(() => J.Format("Skipping an attribute with flags 0x%02X and datatype 0x%02X", found.Flags,
                found.Datatype));
        return null;
    }

    private static long BigEndian(byte[] value) {
        long output = 0;
        foreach (byte b in value) {
            output = output << 8 | b;
        }
        return output;
    }

    private static long? Unsigned(byte[] reply, Found found) {
        byte[] value = Value(reply, found, DataType.USINT, DataType.UINT, DataType.UDINT, DataType.ULINT);
        if (value == null) {
            return null;
        }
        int size = found.Datatype switch {
            DataType.USINT => 1,
            DataType.UINT => 2,
            DataType.UDINT => 4,
            _ => 8,
        };
        // a ULINT above 2^63 does not fit a long; none is a plausible size, number or language
        return value.Length == size && (size < 8 || value[0] < 0x80) ? BigEndian(value) : null;
    }

    private static long? Nanoseconds(byte[] reply, Found found) {
        byte[] value = Value(reply, found, DataType.ULINT, DataType.TIMESTAMP);
        return value != null && value.Length == 8 && value[0] >= 0 ? BigEndian(value) : null;
    }

    private static long? Rid(byte[] reply, Found found) {
        byte[] value = Value(reply, found, DataType.RID);
        return value != null && value.Length == 4 ? BigEndian(value) : null;
    }

    private static string? ReadName(byte[] reply, Found? found) {
        byte[] value = Value(reply, found, DataType.WSTRING);
        // as s7commplus decode_object_name reads it (issue #325)
        return value == null ? null : Replies.BlockName(value);
    }

    /// <summary>The non-empty texts of a sparse WString array keyed by LCID plus one: each LCID and the bytes sent.</summary>
    private static List<KeyValuePair<long, byte[]>> RawTexts(byte[] reply, Found found) {
        List<KeyValuePair<long, byte[]>> output = new();
        if (found == null || ArrayKind(found.Flags) != SPARSE || found.Datatype != DataType.WSTRING) {
            return output;
        }
        ByteReader input = new ByteReader(reply, found.Offset + 2, reply.Length);
        try {
            while (true) {
                long key = input.VlqU32();
                if (key == 0) {
                    return output;
                }
                byte[] text = PValue.DecodeBody(DataType.WSTRING, input).RawBytes();
                if (text.Length > 0) {
                    output.Add(KeyValuePair.Create((key - 1) & 0xffffffffL, text));
                }
            }
        } catch (DecodeException e) {
            throw new S7CommPlusException("EXPLORE reply has a malformed text array: " + e.Message, e);
        }
    }

    /// <summary>A sparse WString array keyed by LCID plus one, as {language tag: text}.</summary>
    private static Dictionary<string, string> Texts(byte[] reply, Found found) {
        Dictionary<string, string> output = new();
        foreach (KeyValuePair<long, byte[]> text in RawTexts(reply, found)) {
            output.Put(LanguageTag(text.GetKey()), J.NewString(text.GetValue(), Encoding.UTF8));
        }
        return output;
    }

    /// <summary>
    /// The title (<c>.AS_OBJECT_ES_TITLE</c>) or comment texts of the object <c>relationId</c> as
    /// sent: each LCID and the WString's bytes, in order.
    /// </summary>
    internal static List<KeyValuePair<long, byte[]>> RawTexts(byte[] reply, long relationId, long attribute) {
        return RawTexts(reply, FindObjectAttributes(reply, relationId).Attributes.Get(attribute));
    }

    /// <summary>The IdentES document of the block, or null.</summary>
    private static XmlDocument? ParseIdentEs(byte[] reply, Found? found) {
        byte[] blob = Value(reply, found, DataType.BLOB);
        if (blob == null) {
            return null;
        }
        // the PLC puts a version before the stream, so the stream is searched for
        foreach (Blobs.PresetStream stream in Blobs.PresetStreams(blob)) {
            if (!stream.Preset.Kind.Equals("IdentES")) {
                continue;
            }
            try {
                return stream.Xml();
            } catch (S7CommPlusException e) {
                LOG.Warning("IdentES document is not well-formed XML: " + e.Message);
                return null;
            }
        }
        LOG.Warning("No IdentES document in the block's attribute " + BLOCK_IDENT_ES);
        return null;
    }

    /// <summary>The attributes of the first element <c>tag</c> in the document, or an empty map.</summary>
    private static Dictionary<string, string> ElementAttributes(XmlDocument? document, string tag) {
        Dictionary<string, string> output = new();
        if (document == null) {
            return output;
        }
        // ElementTree's .//tag searches below the root only
        foreach (XmlNode node in document.GetElementsByTagName(tag)) {
            if (node == document.DocumentElement) {
                continue;
            }
            foreach (XmlAttribute attribute in node.Attributes!) {
                output[attribute.Name] = attribute.Value;
            }
            return output;
        }
        return output;
    }
}
