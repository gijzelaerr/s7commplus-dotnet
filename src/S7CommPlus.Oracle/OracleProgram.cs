using System.Globalization;
using System.Numerics;
using System.Text;

namespace S7CommPlus;

/// <summary>
/// The conformance corpus's kinds of a program's texts, alarm classes, folders, tag flags, limits, snapshots, traces and
/// block watches; s7commplus-lean's DecodeMain.lean describes what each answer holds. Checks that only s7commplus-lean
/// makes live here, not in the library.
/// </summary>
internal static class OracleProgram {
    /// <summary>Reads the numbers and texts of a case, one after another.</summary>
    private sealed class Case {
        internal readonly ByteReader Input;

        internal Case(byte[] data) {
            Input = new ByteReader(data);
        }

        internal byte[] Raw() => Input.Bytes(Input.U16());

        internal string Text() => Legitimation.StrictUtf8(Raw()) ?? throw DecodeException.Invalid("not UTF-8");

        internal List<long> Ids() {
            List<long> output = new();
            for (int n = Input.U8(); n > 0; n--) {
                output.Add(Input.U32());
            }
            return output;
        }

        internal int Version() {
            return Input.U8() switch {
                0 => Protocol.V1,
                1 => Protocol.V2,
                _ => throw DecodeException.Invalid("unknown version"),
            };
        }
    }

    internal static string Answer(string kind, byte[] data) {
        switch (kind) {
            case "textlists": {
                Case c = new(data);
                int language = c.Input.U16();
                return Joined(";", TextLibrary.TextLists(Objects(c.Input.Rest()), language), list => Slashed(list.Number, list.Language,
                        Joined(",", list.Texts.OrderBy(text => text.Key), text => text.Key + "=" + Hex(text.Value))));
            }
            case "alarmtexts": {
                Case c = new(data);
                int language = c.Input.U16();
                return Joined(";", TextLibrary.AlarmTexts(Objects(c.Input.Rest()), language).OrderBy(alarm => alarm.CpuAlarmId),
                        a => Slashed(a.CpuAlarmId, Hex(a.Texts.InfoText), Hex(a.Texts.Text), Joined("/", a.Texts.AdditionalTexts, Hex)));
            }
            case "station":
                return NetworkParameters.StationName(Objects(data)) is string station ? Hex(station) : "-";
            case "network": {
                NetworkParameters p = NetworkParameters.Parse(Objects(data));
                return Slashed(p.Address, p.SubnetMask, p.Router, p.DeviceName == null ? "-" : Hex(p.DeviceName));
            }
            case "languages":
                return Languages(Objects(data));
            case "listnames":
                return Joined(",", TextLibrary.TextListNames(Objects(data)), name => Hex(name.Key) + "=" + name.Value);
            case "alarmclasses":
                return Joined(";", TextLibrary.AlarmClasses(Objects(data)), c => Slashed(c.Id, Hex(c.Name), c.Priority, Flag(c.Acknowledge),
                        Localized(c.DisplayNames), Localized(c.ShortNames)));
            case "hmiinfo": {
                AlarmDisplay i = AlarmDisplay.Decode(data);
                return i == null ? null : Slashed(i.SyntaxId, i.Version, i.ClientAlarmId, i.Priority, i.AlarmClass, i.Producer, i.GroupId, i.Flags);
            }
            case "listtext":
                return ListText(new Case(data));
            case "program":
                return Program(data);
            case "cpuvars":
                return CpuVariables(new Case(data));
            case "snapvalue":
                return SnapshotValue(new Case(data));
            case "traces":
                return Joined(";", Traces.ToTraces(Objects(data)), t => Slashed(t.ObjectId, Hex(t.Name), Flag(t.Enabled), Flag(t.Permanent),
                        Microseconds(t.Created), t.BufferSize,
                        Hexes(t.Request, t.Trigger, t.Interpretation, t.ClientData, t.Result, t.Samples), Flag(t.IsCompleted)));
            case "measurements":
                return Joined(";", Traces.ToStoredTraces(Objects(data)), t => Slashed(t.ObjectId, Hex(t.Name), Microseconds(t.Activated),
                        Microseconds(t.Saved), t.SequenceNumber, t.BufferSize,
                        Hexes(t.Request, t.Trigger, t.Interpretation, t.Result, t.Samples)));
            case "watch":
                return Watch(new Case(data));
            case "jobrequest":
                return JobRequest(new Case(data));
            case "blocktype": {
                Case c = new(data);
                long classId = c.Input.U32();
                ProgramObjectEntry o = new(c.Input.U32(), classId, "", null, null, false, false, c.Input.U32());
                c.Input.Finish();
                return Slashed(o.BlockType, Flag(o.IsFailsafe));
            }
            case "tagflags":
                return TagFlags(new Case(data));
            case "findblock":
                return FindBlock(new Case(data));
            default:
                return null;
        }
    }

    private static List<Explored> Objects(byte[] reply) {
        return Explored.Of(OracleKinds.StrictExplore(reply) ?? throw new S7CommPlusException("not an EXPLORE reply"));
    }

    private static string Hex(string text) => OracleKinds.StrHex(text);

    private static string Hexes(params byte[][] blobs) => Joined("/", blobs, ByteWriter.Hex);

    private static string Flag(bool? value) => value == null ? "-" : value.Value ? "1" : "0";

    private static string Microseconds(DateTimeOffset? time) {
        return time == null ? "-" : J.ValueOf((time.Value - DateTimeOffset.UnixEpoch).Ticks / TimeSpan.TicksPerMicrosecond);
    }

    private static string Localized(Dictionary<long, string> texts) => Joined(",", texts, text => text.Key + "=" + Hex(text.Value));

    /// <summary>The fields with a slash between them, and a dash for null.</summary>
    private static string Slashed(params object[] fields) => Joined("/", fields, field => field == null ? "-" : J.ValueOf(field));

    private static string Joined<T>(string separator, IEnumerable<T> items, Func<T, string> show) => string.Join(separator, items.Select(show));

    private static string Languages(List<Explored> objects) {
        // s7commplus-lean reads only an array of UInt, as PLCs send it.
        return Explored.Find(objects, TextLibrary.TEXT_CONTAINER_RID).Attributes.TryGetValue(TextLibrary.LANGUAGES, out Value value)
                && value is not Value.Array {Datatype: DataType.UINT} ? null : Joined(",", TextLibrary.Languages(objects), id => J.ValueOf(id));
    }

    private static string ListText(Case c) {
        int language = c.Input.U16();
        Dictionary<string, int> names = new(TextLists.PRODIAG_NAMES);
        for (int n = c.Input.U8(); n > 0; n--) {
            string name = c.Text();
            names[name] = c.Input.U16();
        }
        List<TextList> lists = new();
        for (int n = c.Input.U8(); n > 0; n--) {
            int number = c.Input.U16();
            int listLanguage = c.Input.U16();
            int value = c.Input.U16();
            lists.Add(new TextList(number, listLanguage, new Dictionary<int, string> {[value] = Encoding.UTF8.GetString(c.Raw())}));
        }
        List<Alarms.Blob> values = new();
        for (int n = c.Input.U8(); n > 0; n--) {
            long root = c.Input.U32();
            values.Add(new Alarms.Blob(root, c.Raw()));
        }
        return Hex(AlarmTextFiller.Fill(Encoding.UTF8.GetString(c.Input.Rest()), values, new TextLists([], lists, names), language));
    }

    private static string Program(byte[] data) {
        ProgramStructure p = ProgramStructure.Parse(Objects(data));
        if (p.Xml.Contains('\ufffd')) {
            return null; // s7commplus-lean refuses a document that is not UTF-8
        }
        string Folder(IReadOnlyList<string> names) => Joined(">", names, Hex);
        return Joined(";", p.Blocks, b => Slashed(b.RelationId, b.Number, Hex(b.Name), Hex(b.BlockType), Hex(b.Subtype), Hex(b.Language),
                Hex(b.Modified), Folder(b.Folder)))
                + "|" + Joined(";", p.TagTables, t => Slashed(Hex(t.Name), Hex(t.Modified), Folder(t.Folder)));
    }

    private static string CpuVariables(Case c) {
        int what = c.Input.U8();
        if (what == 2) {
            byte[] reply = c.Raw();
            MemoryUsage m = CpuUsage.ToMemoryUsage(CpuUsage.Variables(reply, CpuUsage.MEMORY_VARIABLES.Length, "read"),
                    CpuUsage.Variables(c.Input.Rest(), CpuUsage.MEMORY_CARD_VARIABLES.Length, null));
            return Joined("/", new[] {m.Load, m.Work, m.Code, m.Data, m.Retain}, area => area == null ? "-" : area.Total + ":" + area.Used);
        }
        if (what > 1) {
            return null;
        }
        Dictionary<int, BigInteger> values = CpuUsage.Variables(c.Input.Rest(),
                what == 0 ? CpuUsage.CYCLE_TIME_VARIABLES.Length : CpuUsage.LIMIT_VARIABLES.Length, "read");
        return Joined("/", what == 0 ? [4, 3, 2, 1, 0] : Enumerable.Range(0, 8), i => values.TryGetValue(i, out BigInteger value)
                ? value.ToString(CultureInfo.InvariantCulture) : "-");
    }

    private static string SnapshotValue(Case c) {
        int[] datatypes = {DataType.RID, DataType.ULINT, DataType.BLOB, DataType.UDINT};
        int what = c.Input.U8();
        if (what >= datatypes.Length) {
            return null;
        }
        PValue value = DataBlockSnapshot.ValueOf(c.Input.Rest(), datatypes[what], "read");
        return what == 2 ? ByteWriter.Hex(value.Data) : J.ToUnsignedString(value.Bits());
    }

    private static string Watch(Case c) {
        int offset = c.Input.U16();
        BlockWatchResult result = Traces.ToWatchResult(Notification.Decode(c.Input));
        string point = "end/end";
        if (offset <= result.Data.Length - 4) {
            WatchPoint reached = result.WatchPointAt(offset);
            point = Flag(reached.Rlo) + "/" + reached.Executions;
        }
        return Slashed(result.SequenceNumber, Flag(result.Enabled), ByteWriter.Hex(result.Data), point);
    }

    private static string JobRequest(Case c) {
        byte[] payload;
        switch (c.Input.U8()) {
            case 0: {
                int version = c.Version();
                payload = CpuUsage.VariablesPayload(c.Input.U32(), c.Ids(), version);
                break;
            }
            case 1:
                payload = Requests.GetVarSubstreamedPayload(c.Input.U32(), c.Ids());
                break;
            case 2:
                payload = Requests.SetVarSubstreamedPayload(c.Input.U32(), c.Ids(), c.Input.Rest());
                break;
            case 3:
                payload = CpuUsage.LimitsPayload(c.Version());
                break;
            case 4: {
                TraceJob job = new(c.Text(), c.Raw(), c.Raw(), c.Raw(), (uint) c.Input.U32());
                int flags = c.Input.U8();
                if (flags > 3) {
                    return null;
                }
                payload = Traces.TracePayload(job with {ClientData = (flags & 1) != 0 ? c.Raw() : null, Permanent = (flags & 2) != 0});
                break;
            }
            case 5:
                payload = Traces.WatchPayload(c.Input.U32(), c.Text(), c.Raw(), c.Raw());
                break;
            case 6:
                payload = Traces.WatchSubscriptionPayload(c.Input.U32(), c.Input.U32(), c.Input.U32(), c.Text());
                break;
            default:
                return null;
        }
        c.Input.Finish();
        return ByteWriter.Hex(payload);
    }

    private static string FindBlock(Case c) {
        List<ProgramObjectEntry> entries = new();
        for (int n = c.Input.U8(); n > 0; n--) {
            long rid = c.Input.U32();
            long classId = c.Input.U32();
            string entryName = c.Text();
            long entryNumber = c.Input.U32();
            entries.Add(new ProgramObjectEntry(rid, classId, entryName, entryNumber == 0 ? null : entryNumber));
        }
        string[] types = {"DB", "FB", "FC", "OB", "SFB", "SFC"};
        string type = types.ElementAtOrDefault(c.Input.U8()) ?? "OB";
        string name = c.Input.U8() == 0 ? c.Text() : null;
        long number = name != null ? 0 : c.Input.U32();
        c.Input.Finish();
        if (name == null && number is < 1 or > 0xffff) {
            return null;
        }
        return J.ValueOf(name == null && type == "DB" ? Protocol.Ids.DB_ACCESS_AREA_BASE | number
                : S7CommPlusClient.FindBlock(entries, type, name, (int) number));
    }

    /// <summary>Retain, accessible, writable and visible of every tag of a small program.</summary>
    private static string TagFlags(Case c) {
        List<TypeInfoTree.PObject> types = new();
        for (int n = c.Input.U8(); n > 0; n--) {
            long rid = c.Input.U32();
            c.Input.U32(); // its size
            int start = c.Input.Offset;
            TypeInfo.VartypeList.Decode(c.Input);
            int middle = c.Input.Offset;
            TypeInfo.VarnameList.Decode(c.Input);
            byte[] data = c.Input.Data;
            TypeInfoTree.PObject type = TypeInfoTree.TypeOf(rid, data[start..middle], data[middle..c.Input.Offset]);
            if (type.vartypes.Exists(element => (element.offsetInfo.oneDim || element.offsetInfo.multiDim)
                    && element.offsetInfo.arrayElementCount > 1000)) {
                return null;
            }
            if (type.vartypes.Count != 0) {
                types.Add(type);
            }
        }
        List<TypeInfoTree.Node> roots = new();
        for (int n = c.Input.U8(); n > 0; n--) {
            roots.Add(TypeInfoTree.Node.Root(c.Text(), c.Input.U32(), c.Input.U32()));
        }
        for (int n = c.Input.U8(); n > 0; n--) {
            c.Text(); // a name to find
        }
        TypeInfoTree.BuildTree(roots, types);
        List<Tag> tags = TypeInfoTree.Flatten(roots);
        return tags.Count > 1000 ? null : Joined(";", tags, tag => Hex(tag.Name) + "/" + Flag(tag.Retain) + Flag(tag.Accessible)
                + Flag(tag.Writable) + Flag(tag.Visible));
    }
}
