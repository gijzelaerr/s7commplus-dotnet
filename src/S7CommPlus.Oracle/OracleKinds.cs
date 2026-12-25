using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;



/// <summary>
/// The kinds of the s7commplus-lean conformance corpus whose CONSUMED is always 0, for
/// <c>DecodeOracle</c>. Each answers its RESULT, or null for <c>err</c>. Checks that only
/// s7commplus-lean makes (the strict EXPLORE form, for one) live here, not in the library.
/// </summary>
static class OracleKinds {

    internal static string Hex(byte[] data) {
        return ByteWriter.Hex(data);
    }

    internal static string StrHex(string text) {
        return Hex(text.JGetBytes(Encoding.UTF8));
    }

    internal static string HexOrDash(string text) {
        return text == null ? "-" : StrHex(text);
    }

    internal static string Opt(object value) {
        return value == null ? "-" : value.ToString();
    }

    internal static int U16(byte[] data, int at) {
        return (data[at] & 0xff) << 8 | (data[at + 1] & 0xff);
    }

    internal static long U32(byte[] data, int at) {
        return ((long) U16(data, at) << 16) | (uint) U16(data, at + 2);
    }

    internal static string Answer(string kind, byte[] data) {
        switch (kind) {
            case "sessioninfo":
                return SessionInfo(data);
            case "varreply": {
                PlcInfo.Variable v = PlcInfo.ParseVariableReply(data, "Read");
                return v.Datatype + "/" + Hex(v.Value);
            }
            case "clock": {
                DateTimeOffset t = PlcInfo.ClockFromReply(data);
                return J.ToUnsignedString(J.FloorDiv(t.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks, 10));
            }
            case "im0":
                return ImRecord(0, data);
            case "im1":
                return ImRecord(1, data);
            case "im2":
                return ImRecord(2, data);
            case "im3":
                return ImRecord(3, data);
            case "readreply":
                return ReadReply(data);
            case "writereply":
                return WriteReply(data);
            case "createobj":
                return CreateObject(data);
            case "cpustate": {
                List<List<Item>> trees = StrictExplore(data);
                if (trees == null || !HasObject(trees, Protocol.Ids.NATIVE_THE_CPU_EXEC_UNIT_RID)) {
                    return null;
                }
                return PlcInfo.ParseCpuState(data);
            }
            case "inflate":
                return Inflate(data);
            case "presets": {
                StringJoiner text = new StringJoiner(";");
                foreach (Blobs.Header h in Blobs.PresetHeaders(data)) {
                    text.Add(h.Offset + ":" + h.Preset.Kind.Replace(' ', '_') + ":"
                            + J.Format("%08x", h.Preset.Version));
                }
                return text.Length == 0 ? "none" : text.ToString();
            }
            case "gcm24": {
                if (data.Length < 32) {
                    return null;
                }
                byte[][] isSealed = OracleHooks.Gcm24(Slice(data, 0, 16), Slice(data, 16, 32), Slice(data, 32, data.Length));
                return Hex(isSealed[0]) + "/" + Hex(isSealed[1]);
            }
            case "plcsimecho": {
                byte[] patched = Requests.PatchPlcsimSessionVersion(data);
                return patched.Length == 0 ? "-" : Hex(patched);
            }
            case "plcsimblob": {
                if (data.Length != 20 + 24 + 24 + 16 + 32 + 64) {
                    return null;
                }
                byte[][] blob = OracleHooks.PlcsimBlob(Slice(data, 0, 20), Slice(data, 116, 180), Slice(data, 20, 44),
                        Slice(data, 44, 68), Slice(data, 68, 84), Slice(data, 84, 116));
                return blob == null ? null : Hex(blob[0]) + "/" + Hex(blob[1]);
            }
            case "plcsimlegit": {
                if (data.Length < 156) {
                    return null;
                }
                string password = Legitimation.StrictUtf8(Slice(data, 156, data.Length));
                if (password == null) {
                    return null;
                }
                byte[] blob = OracleHooks.PlcsimLegitimation(Slice(data, 0, 20), Slice(data, 92, 156), Slice(data, 20, 44),
                        password, Slice(data, 44, 60), Slice(data, 60, 92));
                return blob == null ? null : Hex(blob);
            }
            case "programobjects":
                return ProgramObjects(data);
            case "blockprops":
                return BlockProperties(data);
            case "identes":
                return IdentEs(data);
            case "explorexml": {
                if (data.Length < 2 || 2 + U16(data, 0) > data.Length) {
                    return null;
                }
                int n = U16(data, 0);
                bool[] refused = {false};
                string text = Blobs.FindAndDecompressWith(Slice(data, 2 + n, data.Length),
                        n == 0 ? [] : J.ListOf<byte[]>(Slice(data, 2, 2 + n)), refused);
                if (refused[0]) {
                    return null;
                }
                return text == null ? "none" : "t" + StrHex(text);
            }
            case "xml": {
                string text = Legitimation.StrictUtf8(data);
                return text == null ? null : Xml(text);
            }
            case "interface": {
                if (data.Length < 3) {
                    return null;
                }
                string text = Legitimation.StrictUtf8(Slice(data, 3, data.Length));
                return text == null ? null : InterfaceText(BlockInterface.FromXml(text, U16(data, 0), data[2] & 0xff));
            }
            case "tagxml": {
                string text = Legitimation.StrictUtf8(data);
                return text == null ? null : InterfaceText(BlockInterface.FromTagXml(J.ListOf(text)));
            }
            case "idpath":
                return IdPath(data);
            case "commentobjects":
                return CommentObjects(data);
            case "linecomments": {
                if (data.Length < 1 || 1 + (data[0] & 0xff) > data.Length) {
                    return null;
                }
                int n = data[0] & 0xff;
                string key = Legitimation.StrictUtf8(Slice(data, 1, 1 + n));
                string text = Legitimation.StrictUtf8(Slice(data, 1 + n, data.Length));
                if (key == null || text == null) {
                    return null;
                }
                Dictionary<string, Dictionary<string, string>> comments = new();
                Comments.AddLineComments(Blobs.ParseXml(text).DocumentElement, key, comments);
                StringJoiner output = new StringJoiner(";");
                foreach (KeyValuePair<string, Dictionary<string, string>> comment in comments.EntrySet()) {
                    StringJoiner texts = new StringJoiner(",");
                    foreach (KeyValuePair<string, string> t in comment.GetValue().EntrySet()) {
                        texts.Add(StrHex(t.GetKey()) + ":" + StrHex(t.GetValue()));
                    }
                    output.Add(StrHex(comment.GetKey()) + "=" + texts);
                }
                return output.Length == 0 ? "none" : output.ToString();
            }
            case "resolve":
                return Resolve(data);
            case "incoming":
                return Incoming(data);
            case "reassemble":
                return Reassemble(data);
            default:
                return null;
        }
    }

    /// <summary>
    /// Whether a SystemEvent may be passed over as s7commplus-lean <c>systemEventSkippable</c>
    /// models it: one of 16 to 19 bytes, or one with no Struct after its 16 fixed bytes. The client
    /// also passes over a Struct with a non-negative return value, as s7commplus does.
    /// </summary>
    internal static bool SystemEventSkippable(byte[] payload) {
        return payload.Length >= 16 && (payload.Length < 20 || U32(payload, 16) != DataType.STRUCT);
    }

    internal static string Incoming(byte[] data) {
        if (data.Length < 2) {
            return null;
        }
        int expected = U16(data, 0);
        byte[] frame = Slice(data, 2, data.Length);
        if (frame.Length < 4 || (frame[0] & 0xff) != Protocol.PROTOCOL_ID) {
            return null;
        }
        int length = U16(frame, 2);
        byte[] body = Slice(frame, 4, Math.Min(frame.Length, 4 + length));
        if ((frame[1] & 0xff) == Protocol.SYSTEM_EVENT) {
            return SystemEventSkippable(body) ? "skip" : null;
        }
        byte[] message = Connection.ApplicationData(new FrameReader.Message(frame[1] & 0xff, body));
        switch (Connection.SortIncoming(message, expected)) {
            case Connection.Incoming.STALE:
                return "stale";
            case Connection.Incoming.NOTIFICATION:
                return "note:" + Hex(message);
            default:
                return "reply";
        }
    }

    /// <summary>A whole received message through <c>FrameReader</c>: its version and its data.</summary>
    internal static string Reassemble(byte[] data) {
        // s7commplus-lean refuses a SystemEvent with a Struct; the client checks its return value.
        int at = 0;
        while (at + 4 <= data.Length) {
            int length = U16(data, at + 2);
            if ((data[at + 1] & 0xff) == Protocol.SYSTEM_EVENT && length > 0) {
                if (at + 4 + length > data.Length || !SystemEventSkippable(Slice(data, at + 4, at + 4 + length))) {
                    return null;
                }
            }
            at += 4 + length;
        }
        Link link = new OneShotLink(data);
        FrameReader reader = new FrameReader(link);
        FrameReader.Message message = reader.ReadAsync(null, CancellationToken.None).GetAwaiter().GetResult();
        if (!reader.Drained) {
            return null;
        }
        return message.Version + ":" + Hex(message.Data);
    }

    /// <summary>
    /// A subscription's reference list attribute value as s7commplus-lean
    /// <c>Subscription.DecodeReferenceList</c> reads it back, with what it took:
    /// <c>ok COUNTER|REF/AREA/params LIDS,[] CONSUMED</c>, or <c>err</c>.
    /// </summary>
    internal static string ReferenceList(byte[] data) {
        try {
            ByteReader input = new ByteReader(data);
            if (input.U8() != 0x20 || input.U8() != DataType.UDINT) {
                return "err";
            }
            long count = input.VlqU32();
            List<long> values = new();
            for (long i = 0; i < count; i++) {
                values.Add(input.VlqU32());
            }
            if (!input.AtEnd() || values.Size() < 3 || values.Get(1) != 0) {
                return "err";
            }
            long header = values.Get(0);
            if ((header & 0xffff) != 0 || header >>> 24 != 0x80) {
                return "err";
            }
            int at = 3;
            StringJoiner items = new StringJoiner(",");
            for (long i = 0; i < values.Get(2); i++) {
                if (at + 6 > values.Size() || values.Get(at + 2) != 0) {
                    return "err";
                }
                long itemHeader = values.Get(at);
                int ids = (int) (itemHeader & 0xffff);
                int tail = values.Size() - (at + 6);
                if (itemHeader >>> 16 != 0x8004 || ids < 2 || ids - 1 > tail) {
                    return "err";
                }
                StringJoiner lids = new StringJoiner(".");
                for (int j = 0; j < ids - 1; j++) {
                    lids.Add(values.Get(at + 6 + j).ToString());
                }
                items.Add(values.Get(at + 1) + "/" + values.Get(at + 3) + "/" + lids);
                at += 6 + ids - 1;
            }
            if (at != values.Size()) {
                return "err";
            }
            return "ok " + ((header >>> 16) & 0xff) + "|" + items + " " + input.Offset;
        } catch (DecodeException) {
            return "err";
        }
    }

    internal static string ProgramObjects(byte[] data) {
        ByteReader input = new ByteReader(data);
        input.VlqU64();
        List<List<Item>> trees = Trees(input);
        if (!AllZero(data, input.Offset)) {
            return null;
        }
        // s7commplus steps over relations and tag lists byte by byte: those are refused.
        foreach (List<Item> tree in trees) {
            foreach (Item item in tree) {
                if (item is Item.Relation || item is Item.Vartypes || item is Item.Varnames) {
                    return null;
                }
            }
        }
        StringJoiner text = new StringJoiner(";");
        foreach (ProgramObjectEntry o in Replies.ProgramObjects(data)) {
            text.Add(o.Rid + ":" + o.ClassId + ":" + StrHex(o.Name) + ":" + Opt(o.LanguageCode) + ":"
                    + (o.KnowhowProtected ? 1 : 0) + ":" + (o.Unlinked ? 1 : 0) + ":" + Opt(o.BlockNumber));
        }
        return text.Length == 0 ? "none" : text.ToString();
    }

    internal static string Texts(List<KeyValuePair<long, byte[]>> texts) {
        StringJoiner text = new StringJoiner(",");
        foreach (KeyValuePair<long, byte[]> entry in texts) {
            text.Add(entry.GetKey() + "=" + Hex(entry.GetValue()));
        }
        return text.ToString();
    }

    internal static string BlockProperties(byte[] data) {
        if (data.Length < 4) {
            return null;
        }
        long rid = U32(data, 0);
        byte[] reply = Slice(data, 4, data.Length);
        if (StrictExplore(reply) == null) {
            return null;
        }
        BlockPropertiesReply p = BlockPropertiesReply.Parse(reply, rid);
        string type = p.BlockType;
        return string.Join("/", Opt(type), p.Name == null ? "-" : StrHex(p.Name), Opt(p.Number), Opt(p.Language),
                Opt(p.LoadMemory), Opt(p.WorkMemory), Opt(p.BlockModifiedNs), Opt(p.InterfaceModifiedNs),
                Opt(p.DataModifiedNs), Opt(p.LastLoadedNs),
                Texts(BlockPropertiesReply.RawTexts(reply, rid, BlockPropertiesReply.AS_OBJECT_ES_TITLE)),
                Texts(BlockPropertiesReply.RawTexts(reply, rid, BlockPropertiesReply.AS_OBJECT_ES_COMMENT)), Opt(p.TypeInfoRid),
                // a data block's kind comes from its IdentES document, which the reply lacks
                "DB".Equals(type) ? "?" : "-");
    }

    internal static string IdentEs(byte[] data) {
        if (data.Length < 9) {
            return null;
        }
        int flags = data[0] & 0xff;
        string text = Legitimation.StrictUtf8(Slice(data, 9, data.Length));
        if (text == null) {
            return null;
        }
        System.Xml.XmlDocument document = null;
        if (text.Length != 0) {
            try {
                document = Blobs.ParseXml(text);
            } catch (S7CommPlusException) {
                document = null;
            }
        }
        BlockPropertiesReply.IdentEs d = BlockPropertiesReply.DecodeIdentEs(document, (flags & 1) != 0 ? "DB" : "FB",
                (flags & 2) != 0 ? U32(data, 1) : null, (flags & 4) != 0 ? U32(data, 5) : null);
        return string.Join("/", HexOrDash(d.Author), HexOrDash(d.Family), HexOrDash(d.UserDefinedId),
                HexOrDash(d.Version), HexOrDash(d.DatablockType), Opt(d.DbKind), HexOrDash(d.DbTypeName),
                Opt(d.DbTypeNumber));
    }

    /// <summary>An element as ElementTree holds it.</summary>
    internal sealed class XmlElement {
        internal string tag;
        internal List<string[]> attributes = new();
        internal StringBuilder text;
        internal StringBuilder tail;
        internal List<XmlElement> children = new();
    }

    private static string Qualified(string uri, string local) {
        return uri == null || uri.IsEmpty() ? local : "{" + uri + "}" + local;
    }

    /// <summary>
    /// A document as ElementTree parses it, in the form s7commplus-lean's <c>xml</c> kind prints:
    /// <c>(TAG,ATTR=VALUE...,TEXT,CHILD...,TAIL)</c>. The library parser (<c>Blobs.ParseXml</c>)
    /// must accept it too; StAX gives the attributes in document order, which DOM does not keep.
    /// </summary>
    internal static string Xml(string text) {
        try {
            Blobs.ParseXml(text);
        } catch (S7CommPlusException) {
            return null;
        }
        var settings = new System.Xml.XmlReaderSettings {
            DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null, IgnoreWhitespace = false,
            IgnoreComments = true, IgnoreProcessingInstructions = true,
        };
        try {
            using var reader = System.Xml.XmlReader.Create(new StringReader(text), settings);
            LinkedList<XmlElement> open = new();
            XmlElement root = null;
            XmlElement last = null; // the element whose tail text goes to, when one closed last
            while (reader.Read()) {
                switch (reader.NodeType) {
                    case System.Xml.XmlNodeType.Element: {
                        XmlElement element = new XmlElement();
                        element.tag = Qualified(reader.NamespaceURI, reader.LocalName);
                        bool empty = reader.IsEmptyElement;
                        if (reader.MoveToFirstAttribute()) {
                            do {
                                if (reader.NamespaceURI != "http://www.w3.org/2000/xmlns/") {
                                    element.attributes.Add(new string[] {Qualified(reader.NamespaceURI, reader.LocalName), reader.Value});
                                }
                            } while (reader.MoveToNextAttribute());
                            reader.MoveToElement();
                        }
                        if (open.IsEmpty()) {
                            root = element;
                        } else {
                            open.Peek().children.Add(element);
                        }
                        last = null;
                        if (empty) {
                            last = element;
                        } else {
                            open.Push(element);
                        }
                        break;
                    }
                    case System.Xml.XmlNodeType.EndElement:
                        last = open.Pop();
                        break;
                    case System.Xml.XmlNodeType.Text:
                    case System.Xml.XmlNodeType.CDATA:
                    case System.Xml.XmlNodeType.Whitespace:
                    case System.Xml.XmlNodeType.SignificantWhitespace: {
                        if (open.IsEmpty()) {
                            break;
                        }
                        if (last != null) {
                            if (last.tail == null) {
                                last.tail = new StringBuilder();
                            }
                            last.tail.Append(reader.Value);
                        } else {
                            XmlElement parent = open.Peek();
                            if (parent.text == null) {
                                parent.text = new StringBuilder();
                            }
                            parent.text.Append(reader.Value);
                        }
                        break;
                    }
                }
            }
            if (root == null) {
                return null;
            }
            StringBuilder output = new StringBuilder();
            Render(root, output, false);
            return output.ToString();
        } catch (System.Xml.XmlException) {
            return null;
        }
    }

    private static string OptionalText(StringBuilder text) {
        return text == null ? "-" : "t" + StrHex(text.ToString());
    }

    private static void Render(XmlElement element, StringBuilder output, bool tail) {
        output.Append('(').Append(StrHex(element.tag));
        foreach (string[] attribute in element.attributes) {
            output.Append(',').Append(StrHex(attribute[0])).Append('=').Append(StrHex(attribute[1]));
        }
        output.Append(',').Append(OptionalText(element.text));
        foreach (XmlElement child in element.children) {
            output.Append(',');
            Render(child, output, true);
        }
        output.Append(',').Append(tail ? OptionalText(element.tail) : "-").Append(')');
    }

    internal static void MemberText(BlockInterface.Member m, StringBuilder output) {
        output.Append('(').Append(string.Join(":", StrHex(m.Name), StrHex(m.DataType), J.LongToString(m.Lid),
                J.LongToString(m.Offset), J.LongToString(m.Rid), StrHex(m.Section), J.LongToString(m.Id),
                HexOrDash(m.ReferencedType)));
        foreach (BlockInterface.Member field in m.Fields) {
            output.Append(',');
            MemberText(field, output);
        }
        output.Append(')');
    }

    internal static string InterfaceText(BlockInterface i) {
        StringBuilder output = new StringBuilder("[");
        foreach (BlockInterface.Member m in i.Members) {
            MemberText(m, output);
        }
        StringJoiner references = new StringJoiner(",");
        foreach (string reference in i.References) {
            references.Add(StrHex(reference));
        }
        return output.Append("];").Append(HexOrDash(i.Source)).Append(';').Append(HexOrDash(i.Kind)).Append(';')
                .Append(references).ToString();
    }

    internal static string IdPath(byte[] data) {
        if (data.Length < 1) {
            return null;
        }
        int n = data[0] & 0xff;
        if (1 + n + 2 > data.Length) {
            return null;
        }
        string path = Legitimation.StrictUtf8(Slice(data, 1, 1 + n));
        int m = U16(data, 1 + n);
        int start = 3 + n;
        if (path == null || start + m > data.Length) {
            return null;
        }
        string main = Legitimation.StrictUtf8(Slice(data, start, start + m));
        string typesText = Legitimation.StrictUtf8(Slice(data, start + m, data.Length));
        if (main == null || typesText == null) {
            return null;
        }
        BlockInterface i = BlockInterface.FromXml(main);
        Dictionary<string, List<BlockInterface.Member>> types = new();
        if (typesText.Length != 0) {
            BlockInterface t = BlockInterface.FromXml(typesText);
            foreach (string reference in i.References) {
                types.Put(reference, t.Members);
            }
        }
        string name = BlockInterface.ResolveIdPath(i.Members, path, types);
        return name == null ? "none" : StrHex(name);
    }

    internal static string CommentObjects(byte[] data) {
        ByteReader input = new ByteReader(data);
        input.VlqU64();
        // s7commplus scans for the first object: only replies where it follows are taken
        int start = input.Offset;
        if (start < data.Length && (data[start] & 0xff) != 0xa1 && IndexOf(Slice(data, start, data.Length), new byte[] {(byte) 0xa1}) >= 0) {
            return null;
        }
        Trees(input);
        StringJoiner text = new StringJoiner(";");
        foreach (Comments.Candidate c in Comments.Candidates(data)) {
            StringJoiner fields = new StringJoiner(":");
            fields.Add(J.LongToString(c.RelationId)).Add(J.LongToString(c.ClassId)).Add(StrHex(c.Name))
                    .Add(c.Area ? "1" : "0").Add(c.Root ? "1" : "0");
            foreach (byte[] document in c.Documents) {
                fields.Add(Hex(document));
            }
            text.Add(fields.ToString());
        }
        return text.Length == 0 ? "none" : text.ToString();
    }

    /// <summary>A UInt16 length and that many bytes of UTF-8, from <c>at[0]</c>, which moves past them.</summary>
    private static string Str16(byte[] data, int[] at) {
        if (at[0] + 2 > data.Length) {
            return null;
        }
        int n = U16(data, at[0]);
        if (at[0] + 2 + n > data.Length) {
            return null;
        }
        string text = Legitimation.StrictUtf8(Slice(data, at[0] + 2, at[0] + 2 + n));
        at[0] += 2 + n;
        return text;
    }

    private static Blobs.PresetStream Stream(string kind, string text) {
        return new Blobs.PresetStream(new Blobs.Preset(0, kind, 0), 0, text);
    }

    private static string TextsText(IReadOnlyDictionary<string, string> texts) {
        StringJoiner output = new StringJoiner(",");
        foreach (KeyValuePair<string, string> t in texts) {
            output.Add(StrHex(t.GetKey()) + ":" + StrHex(t.GetValue()));
        }
        return output.ToString();
    }

    /// <summary>Blocks and areas as <c>Comments.Collector.add</c> collects them, resolved, and queries on the result.</summary>
    internal static string Resolve(byte[] data) {
        if (data.Length < 6) {
            return null;
        }
        long maxComments = U32(data, 0);
        int maxDepth = data[4] & 0xff;
        int count = data[5] & 0xff;
        int[] at = {6};
        Comments.Collector collector = new Comments.Collector();
        for (int r = 0; r < count; r++) {
            if (at[0] >= data.Length) {
                return null;
            }
            int kind = data[at[0]++] & 0xff;
            List<Blobs.PresetStream> streams = new();
            Comments.Candidate candidate;
            if (kind <= 1) {
                string name = Str16(data, at);
                string iface = name == null ? null : Str16(data, at);
                string lines = iface == null ? null : Str16(data, at);
                if (lines == null) {
                    return null;
                }
                if (name.IsEmpty()) {
                    continue;
                }
                candidate = new Comments.Candidate(0, 0, name, false, kind == 0, []);
                if (iface.Length != 0) {
                    streams.Add(Stream("IntfDesc", iface));
                }
                if (lines.Length != 0) {
                    streams.Add(Stream("LineComm", lines));
                }
            } else if (kind == 2) {
                if (at[0] >= data.Length) {
                    return null;
                }
                int index = data[at[0]++] & 0xff;
                string tags = Str16(data, at);
                string lines = tags == null ? null : Str16(data, at);
                if (lines == null || index >= TypeInfoTree.PROCESS_AREAS.Size()) {
                    return null;
                }
                TypeInfoTree.ProcessArea area = TypeInfoTree.PROCESS_AREAS.Get(index);
                candidate = new Comments.Candidate(area.AccessRid, 0, area.Name, true, false, []);
                if (tags.Length != 0) {
                    streams.Add(Stream("IntfDescTag", tags));
                }
                if (lines.Length != 0) {
                    streams.Add(Stream("TagLineComm", lines));
                }
            } else {
                return null;
            }
            collector.AddStreams(candidate, streams);
        }
        if (at[0] >= data.Length) {
            return null;
        }
        int queryCount = data[at[0]++] & 0xff;
        List<string[]> queries = new();
        for (int q = 0; q < queryCount; q++) {
            string name = Str16(data, at);
            string language = name == null ? null : Str16(data, at);
            if (language == null) {
                return null;
            }
            queries.Add(new string[] {name, language.IsEmpty() ? null : language});
        }
        Comments resolved = collector.Resolve((int) Math.Min(maxComments, int.MaxValue), maxDepth);
        StringJoiner entries = new StringJoiner(";");
        foreach (string name in resolved.Keys) {
            entries.Add(StrHex(name) + "=" + TextsText(resolved.GetTexts(name)));
        }
        StringJoiner languages = new StringJoiner(",");
        foreach (string language in resolved.Languages) {
            languages.Add(StrHex(language));
        }
        StringJoiner answers = new StringJoiner(",");
        foreach (string[] query in queries) {
            string found = query[1] == null ? resolved.Find(query[0]) : resolved.Find(query[0], query[1]);
            answers.Add(HexOrDash(found) + "/" + TextsText(resolved.GetTexts(query[0])));
        }
        string text = entries + "|" + languages + "|" + answers;
        return text;
    }

    /// <summary>A struct attribute or member: its members in order, each a <c>Value</c> or a <c>Struct</c>.</summary>
    internal sealed record Struct(List<KeyValuePair<long, object>> Members) {}

    /// <summary>The members of the struct that starts after <c>at[0]</c>, which moves past its end.</summary>
    private static Struct StructValue(List<Item> items, int[] at) {
        List<KeyValuePair<long, object>> members = new();
        while (at[0] < items.Size()) {
            Item item = items.Get(at[0]++);
            if (item is Item.Member m) {
                members.Add(new KeyValuePair<long, object>(m.Key, m.Value));
            } else if (item is Item.MemberStruct ms) {
                members.Add(new KeyValuePair<long, object>(ms.Key, StructValue(items, at)));
            } else if (item is Item.StructEnd) {
                break;
            }
        }
        return new Struct(members);
    }

    /// <summary>The outermost object's attributes, in order, each a <c>Value</c> or a <c>Struct</c>.</summary>
    private static List<KeyValuePair<long, object>> Attributes(List<Item> items) {
        List<KeyValuePair<long, object>> output = new();
        int depth = 0;
        int[] at = {0};
        while (at[0] < items.Size()) {
            Item item = items.Get(at[0]++);
            if (item is Item.ObjectStart) {
                depth++;
            } else if (item is Item.ObjectEnd) {
                depth--;
            } else if (item is Item.Attribute a) {
                if (depth == 1) {
                    output.Add(new KeyValuePair<long, object>(a.Id, a.Value));
                }
            } else if (item is Item.AttributeStruct sa) {
                Struct members = StructValue(items, at);
                if (depth == 1) {
                    output.Add(new KeyValuePair<long, object>(sa.Id, members));
                }
            }
        }
        return output;
    }

    /// <summary>The last entry with this key, or null.</summary>
    private static object Last(List<KeyValuePair<long, object>> entries, long key) {
        object found = null;
        foreach (KeyValuePair<long, object> e in entries) {
            if (e.GetKey() == key) {
                found = e.GetValue();
            }
        }
        return found;
    }

    private static bool Has(List<KeyValuePair<long, object>> entries, long key) {
        foreach (KeyValuePair<long, object> e in entries) {
            if (e.GetKey() == key) {
                return true;
            }
        }
        return false;
    }

    private static byte[] Blob(PValue value) {
        return value != null && value.Datatype == DataType.BLOB ? value.Data : null;
    }

    private static PValue ScalarOf(object value) {
        return value is Value.Scalar s ? s.Value : null;
    }

    /// <summary>
    /// One alarm object as s7commplus <c>_alarm_from_object</c> reads it, raw (s7commplus-lean
    /// <c>alarmRecord</c> and <c>alarmRecordText</c>), or null when one of its five integer
    /// fields is not an integer, which <c>int()</c> refuses.
    /// </summary>
    internal static string AlarmRecord(List<Item> tree) {
        List<KeyValuePair<long, object>> attributes = Attributes(tree);
        StringJoiner output = new StringJoiner("|");
        foreach (long id in new long[] {Alarms.ALARM_DAI_CPU_ALARM_ID, Alarms.ALARM_DAI_ALL_STATES_INFO, Alarms.ALARM_DAI_DOMAIN,
            Alarms.ALARM_DAI_MESSAGE_TYPE, Alarms.ALARM_DAI_SEQUENCE_COUNTER}) {
            object value = Last(attributes, id);
            if (value == null && !Has(attributes, id)) {
                output.Add("0");
                continue;
            }
            string integer = value is Value v ? ObjectTree.PythonInt(v) : null;
            if (integer == null) {
                return null;
            }
            output.Add(integer);
        }
        object name = Last(attributes, Protocol.Ids.OBJECT_VARIABLE_TYPE_NAME);
        PValue nameValue = ScalarOf(name);
        output.Add(name == null ? "" : nameValue != null && nameValue.Datatype == DataType.WSTRING ? Hex(nameValue.Data) : "?");
        bool coming = Has(attributes, Alarms.ALARM_DAI_COMING);
        object state = Last(attributes, coming ? Alarms.ALARM_DAI_COMING : Alarms.ALARM_DAI_GOING);
        PValue stateScalar = ScalarOf(state);
        bool unknown = state == null || (stateScalar != null && stateScalar.Datatype == DataType.NULL);
        output.Add(unknown ? "unknown" : coming ? "coming" : "going");
        List<KeyValuePair<long, object>> members = !unknown && state is Struct st ? st.Members : [];
        foreach (long key in new long[] {3475, 3646}) {
            object member = Last(members, key);
            string integer = member is Value v ? ObjectTree.PythonInt(v) : null;
            output.Add(integer == null ? "-" : integer);
        }
        byte[] hmi = Blob(ScalarOf(Last(attributes, Alarms.ALARM_DAI_HMI_INFO)));
        output.Add(Hex(hmi == null ? new byte[0] : hmi));
        StringJoiner values = new StringJoiner(",");
        if (Last(members, 3476) is Value.BlobArray array) {
            foreach (PValue v in array.Values) {
                byte[] data = Blob(v);
                if (data != null) {
                    values.Add(Hex(data));
                }
            }
        }
        output.Add(values.ToString());
        // texts keyed language << 16 | text id, a key sent twice keeping its first place and its last value
        Dictionary<long, PValue> entries = new();
        object texts = Last(attributes, Alarms.ALARM_DAI_TEXTS);
        if (texts is Value.Sparse sparse) {
            foreach (Value.Entry e in sparse.Entries) {
                entries.Put(e.Key, e.Value);
            }
        } else if (texts is Struct textStruct) {
            foreach (KeyValuePair<long, object> e in textStruct.Members) {
                entries.Put(e.GetKey(), ScalarOf(e.GetValue()));
            }
        }
        Dictionary<long, Dictionary<long, byte[]>> languages = new();
        foreach (KeyValuePair<long, PValue> e in entries.EntrySet()) {
            byte[] data = Blob(e.GetValue());
            if (data != null) {
                languages.ComputeIfAbsent(e.GetKey() >>> 16, k => new()).PutIfAbsent(e.GetKey() & 0xffff, data);
            }
        }
        StringJoiner textList = new StringJoiner(",");
        foreach (KeyValuePair<long, Dictionary<long, byte[]>> language in languages.EntrySet()) {
            StringJoiner byId = new StringJoiner("/");
            for (long id = 1; id < 12; id++) {
                byte[] text = language.GetValue().Get(id);
                byId.Add(text == null ? "" : Hex(text));
            }
            textList.Add(language.GetKey() + "=" + byId);
        }
        output.Add(textList.ToString());
        return output.ToString();
    }

    /// <summary>The alarm objects of the object trees at the start: <c>ok RECORDS CONSUMED</c>, or <c>err</c>.</summary>
    internal static string AlarmRecords(byte[] data) {
        try {
            ByteReader input = new ByteReader(data);
            StringJoiner records = new StringJoiner(";");
            foreach (List<Item> tree in Trees(input)) {
                if (!(tree.Get(0) is Item.ObjectStart o) || o.ClassId != Alarms.ALARM_DAI_CLASS_RID) {
                    continue;
                }
                string record = AlarmRecord(tree);
                if (record == null) {
                    return "err";
                }
                records.Add(record);
            }
            return "ok " + records + " " + input.Offset;
        } catch (DecodeException) {
            return "err";
        }
    }

    internal static byte[] Slice(byte[] data, int from, int to) {
        return J.CopyOfRange(data, from, to);
    }

    /// <summary>A raw deflate stream with a preset dictionary, as zlib inflates it: the output, or "truncated".</summary>
    internal static string Inflate(byte[] data) {
        if (data.Length < 2 || 2 + U16(data, 0) > data.Length) {
            return null;
        }
        int n = U16(data, 0);
        try {
            return Hex(S7CommPlus.Inflate.Raw(data, 2 + n, data.Length, Slice(data, 2, 2 + n)).Output);
        } catch (S7CommPlus.Inflate.TruncatedException) {
            return "truncated";
        } catch (S7CommPlus.Inflate.InvalidException) {
            return null;
        }
    }

    internal static string SessionInfo(byte[] data) {
        long[] oms = Legitimation.SessionOmsVersion(data);
        string omsText = oms == null ? "-" : oms[0] + "/" + (oms.Length > 1 ? J.LongToString(oms[1]) : "-");
        string text = Legitimation.SessionVersionString(data);
        DeviceInfo info = text == null || text.JIndexOf('\0') >= 0 ? null : DeviceInfo.Parse(text);
        string device = info == null ? "-"
                : StrHex(info.OrderNumber) + "/" + StrHex(info.Firmware) + "/" + HexOrDash(info.Name) + "/"
                        + Opt(info.Family);
        return omsText + "|" + device;
    }

    private static readonly long[] IM_KEYS = {PlcInfo.IM0_DATA, PlcInfo.IM1_DATA, PlcInfo.IM2_DATA, PlcInfo.IM3_DATA};
    private static readonly int[][] IM_WIDTHS = {[], [32, 22], [16], [54]};

    /// <summary>An I&amp;amp;M record, read through <c>PlcInfo.Identification</c> as the BLOB of a variable reply.</summary>
    internal static string ImRecord(int which, byte[] record) {
        ByteWriter reply = new ByteWriter();
        reply.U8(0).U8(0).U8(DataType.BLOB).VlqU32(0).VlqU32(record.Length).Bytes(record);
        Dictionary<long, byte[]> replies = new();
        replies.Put(IM_KEYS[which], reply.ToByteArray());
        PlcInfo.Identification id = PlcInfo.DecodeIdentification(replies);
        if (which == 0) {
            return Hex(J.CopyOfRange(record, 8, 28)) + "/" + Hex(J.CopyOfRange(record, 28, 44))
                    + "/" + id.HardwareRevision + "/" + id.Firmware;
        }
        StringJoiner fields = new StringJoiner("/");
        int offset = 6;
        foreach (int width in IM_WIDTHS[which]) {
            fields.Add(Hex(J.CopyOfRange(record, offset, offset + width)));
            offset += width;
        }
        return fields.ToString();
    }

    internal static string ReadReply(byte[] data) {
        if (data.Length == 0 || data[0] == 0) {
            return null;
        }
        int count = data[0] & 0xff;
        byte[] payload = J.CopyOfRange(data, 1, data.Length);
        ByteReader input = new ByteReader(payload);
        long returnValue = input.VlqU64();
        Dictionary<long, Value> values = new();
        List<long> valueItems = new();
        for (long item = input.VlqU32(); item != 0; item = input.VlqU32()) {
            valueItems.Add(item);
            values.Put(item, Value.Decode(input));
        }
        Dictionary<long, long> errors = new();
        List<long> errorItems = new();
        for (long item = input.VlqU32(); item != 0; item = input.VlqU32()) {
            errorItems.Add(item);
            errors.Put(item, input.VlqU64());
        }
        if (returnValue != 0 && errorItems.IsEmpty()) {
            return "refused";
        }
        // Each item at most once in each list, all within the request, each answered once.
        if (!WellNumbered(valueItems, count) || !WellNumbered(errorItems, count)) {
            return null;
        }
        StringJoiner text = new StringJoiner(",");
        for (long i = 1; i <= count; i++) {
            Value value = values.Get(i);
            long? error = errors.Get(i);
            bool nullValue = value is Value.Scalar s && s.Value.Datatype == DataType.NULL;
            if (error != null && (value == null || nullValue)) {
                text.Add("-");
            } else if (value != null && error == null) {
                text.Add("v" + Hex(value.RawBytes()));
            } else {
                return null;
            }
        }
        return text.ToString();
    }

    private static bool WellNumbered(List<long> items, int count) {
        HashSet<long> seen = new();
        foreach (long item in items) {
            if (item < 1 || item > count || !seen.Add(item)) {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Whether a SetMultiVariables reply ends its error list with item 0, as s7commplus-lean
    /// <c>decodeWriteReply</c> requires; the client also takes a list cut short.
    /// </summary>
    internal static bool WriteListEnds(byte[] payload) {
        ByteReader input = new ByteReader(payload);
        try {
            input.VlqU64();
            while (true) {
                if (input.VlqU32() == 0) {
                    return true;
                }
                input.VlqU64();
            }
        } catch (DecodeException) {
            return false;
        }
    }

    internal static string WriteReply(byte[] data) {
        if (data.Length == 0 || data[0] == 0) {
            return null;
        }
        int count = data[0] & 0xff;
        byte[] payload = J.CopyOfRange(data, 1, data.Length);
        if (!WriteListEnds(payload)) {
            return null;
        }
        Dictionary<long, long> errors = Replies.WriteErrors(payload, count);
        if (errors == null) {
            return "refused";
        }
        StringJoiner text = new StringJoiner(",");
        for (long i = 1; i <= count; i++) {
            long? error = errors.Get(i);
            text.Add(error == null ? "-" : J.ToUnsignedString(error.Value));
        }
        return text.ToString();
    }

    internal static string CreateObject(byte[] data) {
        CreateObjectReply reply = CreateObjectReply.Decode(data);
        if (reply.ServerSessionVersion == null || reply.ObjectIds.IsEmpty()) {
            return null;
        }
        // s7commplus-lean also decodes the object tree, and wants the version in canonical form.
        ByteReader input = new ByteReader(data);
        input.VlqU64();
        int count = input.U8();
        for (int i = 0; i < count; i++) {
            input.VlqU32();
        }
        Item.DecodeTree(input);
        byte[] needle = new ByteWriter().VlqU32(Protocol.Ids.SERVER_SESSION_VERSION).Bytes(reply.ServerSessionVersion)
                .ToByteArray();
        if (IndexOf(data, needle) < 0) {
            return null;
        }
        return Hex(reply.ServerSessionVersion) + "/"
                + (reply.PublicKeyFingerprint == null ? "-" : StrHex(reply.PublicKeyFingerprint)) + "/"
                + (reply.SessionChallenge == null ? "-" : Hex(reply.SessionChallenge)) + "/"
                + Opt(reply.ServerSessionRole) + "/" + Opt(reply.ServerSessionRoles);
    }

    internal static bool HasObject(List<List<Item>> trees, long relationId) {
        foreach (List<Item> tree in trees) {
            foreach (Item item in tree) {
                if (item is Item.ObjectStart o && o.RelationId == relationId) {
                    return true;
                }
            }
        }
        return false;
    }

    internal static int IndexOf(byte[] data, byte[] needle) {
        return data.AsSpan().IndexOf(needle);
    }

    internal static bool AllZero(byte[] data, int from) {
        for (int i = from; i < data.Length; i++) {
            if (data[i] != 0) {
                return false;
            }
        }
        return true;
    }

    /// <summary>The object trees after <c>in</c>, while each starts with <c>A1</c>.</summary>
    internal static List<List<Item>> Trees(ByteReader input) {
        List<List<Item>> trees = new();
        while (input.Peek() == 0xa1) {
            trees.Add(Item.DecodeTree(input));
        }
        return trees;
    }

    /// <summary>
    /// The object trees of an EXPLORE reply in the strict form s7commplus-lean <c>exploreItems</c>
    /// reads: a zero return value, the ExploreId, the IntegrityId, the objects, then zero bytes or a
    /// VLQ and zero bytes. Null when the reply has another form.
    /// </summary>
    internal static List<List<Item>> StrictExplore(byte[] payload) {
        try {
            ByteReader input = new ByteReader(payload);
            if (input.VlqU64() != 0) {
                return null;
            }
            input.U32();
            input.VlqU32();
            List<List<Item>> trees = Trees(input);
            if (AllZero(payload, input.Offset)) {
                return trees;
            }
            input.VlqU32();
            return AllZero(payload, input.Offset) ? trees : null;
        } catch (DecodeException) {
            return null;
        }
    }

    /// <summary>A link that receives one chunk, then reports the end of the stream.</summary>
    private sealed class OneShotLink : Link {
        private readonly byte[] data;
        private bool given;

        public OneShotLink(byte[] data) {
            this.data = data;
        }

        public bool Connected => true;

        public bool HasInput => true;

        public Task SendAsync(byte[] bytes, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<byte[]> ReceiveAsync(CancellationToken cancellationToken) {
            if (given) {
                throw new EndOfStreamException();
            }
            given = true;
            return Task.FromResult(data);
        }

        public Task WaitReadableAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<bool> FillAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        public Task EndAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public void Dispose() {}
    }
}
