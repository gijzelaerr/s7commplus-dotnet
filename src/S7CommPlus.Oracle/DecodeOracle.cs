using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>
/// Decoder oracle for the s7commplus-lean conformance corpus: <c>KIND HEX</c> lines in,
/// <c>ok RESULT CONSUMED</c> or <c>err</c> out, as <c>DecodeMain.lean</c> answers. Kinds this
/// library does not decode yet answer <c>err</c>.
/// </summary>
internal static class DecodeOracle {

    internal static string Answer(string line) {
        string trimmed = line.JReplaceAll("[\r ]+$", "");
        int space = trimmed.JIndexOf(' ');
        string kind = space < 0 ? trimmed : trimmed.JSubstring(0, space);
        string hex = space < 0 ? "" : trimmed.JSubstring(space + 1);
        if (hex.JIndexOf(' ') >= 0) {
            return "err";
        }
        byte[] data = ByteWriter.Unhex(hex);
        if (data == null) {
            return "err";
        }
        try {
            switch (kind) {
                case "u32": {
                    Vlq.Decoded d = Vlq.DecodeUInt32(data, 0);
                    return "ok " + d.Value + " " + d.Consumed;
                }
                case "u64": {
                    Vlq.Decoded d = Vlq.DecodeUInt64(data, 0);
                    return "ok " + J.ToUnsignedString(d.Value) + " " + d.Consumed;
                }
                case "i32": {
                    Vlq.Decoded d = Vlq.DecodeInt32(data, 0);
                    return "ok " + d.Value + " " + d.Consumed;
                }
                case "i64": {
                    Vlq.Decoded d = Vlq.DecodeInt64(data, 0);
                    return "ok " + d.Value + " " + d.Consumed;
                }
                case "pvalue": {
                    ByteReader input = new ByteReader(data);
                    PValue value = PValue.Decode(input);
                    return "ok " + ByteWriter.Hex(value.RawBytes()) + " " + input.Offset;
                }
                case "challenge":
                    return "ok " + ByteWriter.Hex(Legitimation.DecodeChallenge(data)) + " 0";
                case "level":
                    return "ok " + Legitimation.DecodeProtectionLevel(data) + " 0";
                case "mode": {
                    Legitimation.Mode? mode = Legitimation.DecideMode(Legitimation.SessionVersionString(data));
                    return "ok " + (mode == null ? "none" : mode.Value.WireName()) + " 0";
                }
                case "vartypes": {
                    ByteReader input = new ByteReader(data);
                    TypeInfo.VartypeList list = TypeInfo.VartypeList.Decode(input);
                    StringJoiner text = new StringJoiner(";");
                    foreach (TypeInfo.VartypeElement e in list.Elements) {
                        text.Add(e.Lid + ":" + e.SymbolCrc + ":" + e.Softdatatype + ":" + e.AttributeFlags + ":"
                                + e.BitOffsetFlags());
                    }
                    return "ok " + text + " " + input.Offset;
                }
                case "varnames": {
                    ByteReader input = new ByteReader(data);
                    TypeInfo.VarnameList list = TypeInfo.VarnameList.Decode(input);
                    StringJoiner text = new StringJoiner(",");
                    foreach (byte[] name in list.Names) {
                        text.Add(ByteWriter.Hex(name));
                    }
                    return "ok " + text + " " + input.Offset;
                }
                case "notification": {
                    ByteReader input = new ByteReader(data);
                    Notification n = Notification.Decode(input);
                    return "ok " + NotificationText(n) + " " + input.Offset;
                }
                case "alarm": {
                    ByteReader input = new ByteReader(data);
                    RawAlarmNotification n = RawAlarmNotification.Decode(input);
                    if (!input.AtEnd()) {
                        return "err";
                    }
                    string text = AlarmText(n);
                    return text == null ? "err" : "ok " + text + " " + input.Offset;
                }
                case "alarmrecords":
                    return OracleKinds.AlarmRecords(data);
                case "reflist":
                    return OracleKinds.ReferenceList(data);
                default: {
                    string text = OracleKinds.Answer(kind, data);
                    return text == null ? "err" : "ok " + text + " 0";
                }
            }
        } catch (Exception e) {
            if (Environment.GetEnvironmentVariable("S7COMMPLUS_ORACLE_DEBUG") != null) {
                Console.Error.WriteLine(e);
            }
            return "err";
        }
    }

    private static string Render(SortedDictionary<long, string> entries) {
        StringJoiner text = new StringJoiner(",");
        foreach (KeyValuePair<long, string> entry in entries.EntrySet()) {
            text.Add(entry.GetKey() + "=" + entry.GetValue());
        }
        return text.ToString();
    }

    internal static string NotificationText(Notification n) {
        SortedDictionary<long, string> values = new();
        SortedDictionary<long, string> errors = new();
        foreach (Notification.NotificationItem item in n.Items) {
            if (item is Notification.ValueItem) {
                values.Put(item.Reference, ByteWriter.Hex(((Notification.ValueItem) item).Value.RawBytes()));
            } else {
                errors.Put(item.Reference, J.LongToString(((Notification.ErrorItem) item).Status));
            }
        }
        return n.SubscriptionId + ":" + n.CreditTick + ":" + n.SequenceNumber + ":"
                + (n.HasTimestamp() ? J.ToUnsignedString(n.Timestamp) : "-") + ":" + n.ChangeCounter + ":"
                + Render(values) + ":" + Render(errors);
    }

    private static readonly long[] ALARM_FIELDS = {2670, 2671, 2672, 4079, 7917};

    internal static string AlarmText(RawAlarmNotification n) {
        StringJoiner views = new StringJoiner(",");
        foreach (List<Item> obj in n.AlarmObjects()) {
            List<Item> attributes = ObjectTree.TopAttributes(obj);
            StringJoiner view = new StringJoiner("/");
            foreach (long id in ALARM_FIELDS) {
                Item found = null;
                foreach (Item item in attributes) {
                    long itemId = item is Item.Attribute ? ((Item.Attribute) item).Id
                            : ((Item.AttributeStruct) item).Id;
                    if (itemId == id) {
                        found = item;
                    }
                }
                if (found == null) {
                    view.Add("0");
                } else if (found is Item.AttributeStruct) {
                    return null;
                } else {
                    string integer = ObjectTree.PythonInt(((Item.Attribute) found).Value);
                    if (integer == null) {
                        return null;
                    }
                    view.Add(integer);
                }
            }
            views.Add(view.ToString());
        }
        RawAlarmNotification.Section s = n.Alarms;
        Notification h = n.Head;
        return n.SubscriptionId + ":" + h.CreditTick + ":" + h.SequenceNumber + ":"
                + (h.HasTimestamp() ? J.ToUnsignedString(h.Timestamp) : "-") + ":" + h.ChangeCounter + ":"
                + views + (s == null ? "" : "");
    }

    /// <summary>Answers each request line of <paramref name="input"/> on <paramref name="output"/>.</summary>
    public static void Run(TextReader input, TextWriter output) {
        string? line;
        while ((line = input.ReadLine()) != null) {
            output.Write(Answer(line));
            output.Write('\n');
        }
        output.Flush();
    }
}
