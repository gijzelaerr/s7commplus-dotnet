using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>
/// Alarms: the alarm-subscription CreateObject, the alarm EXPLORE, and the decoding of alarm
/// objects from its reply and from alarm notifications, ported from s7commplus <c>alarm.py</c>
/// (whose subscription request matches an S7-1500 reference trace).
/// </summary>
internal static class Alarms {

    internal const long SUBSCRIPTION_RELATION_ID = 0x7fffc001L;
    internal const long REFERENCE_RELATION_ID = 0x51010001L;

    internal const long NATIVE_THE_ALARM_SUBSYSTEM_RID = 8;
    internal const long ALARM_DAI_CPU_ALARM_ID = 2670;
    internal const long ALARM_DAI_ALL_STATES_INFO = 2671;
    internal const long ALARM_DAI_DOMAIN = 2672;
    internal const long ALARM_DAI_COMING = 2673;
    internal const long ALARM_DAI_GOING = 2677;
    internal const long ALARM_DAI_CLASS_RID = 2681;
    internal const long ALARM_DAI_TEXTS = 2715;
    internal const long ALARM_DAI_MESSAGE_TYPE = 4079;
    internal const long ALARM_DAI_HMI_INFO = 7813;
    internal const long ALARM_DAI_SEQUENCE_COUNTER = 7917;
    internal const long ALARM_SUBSCRIPTION_REF_ALARM_DOMAIN = 2659;
    internal const long ALARM_SUBSCRIPTION_REF_ITS_ALARM_SUBSYSTEM = 2660;
    internal const long ALARM_SUBSCRIPTION_REF_CLASS_RID = 2662;
    internal const long ALARM_SUBSYSTEM_UPDATE_RELEVANT_DAI = 2667;
    internal const long ALARM_SUBSCRIPTION_REF_ALARM_DOMAIN_FILTER = 7731;
    internal const long ALARM_SUBSCRIPTION_REF_SEND_TEXTS = 8173;
    internal const long ALARM_SUBSCRIPTION_REF_TEXT_LANGUAGES = 8181;
    internal const long SUBSCRIPTION_REFERENCE_TRIGGER_MODE = 1005;
    internal const long SUBSCRIPTION_DELAY_TIME = 1050;

    internal static readonly System.Text.RegularExpressions.Regex S7_1200_ORDER_NUMBER = new("(?:^|;)\\s*(?:6ES7|6AG1) 21\\d-");
    private static readonly System.Text.RegularExpressions.Regex ASSOCIATED_VALUE_TOKEN = new("@(\\d+)(%[^@]+)@");

    /// <summary>The texts of one alarm in one language (a Windows LCID, such as 1033 for US English).</summary>
    public sealed record AlarmText(long LanguageId, string InfoText, string Text, List<string> AdditionalTexts) {
    }

    /// <summary>An alarm's current state: "coming", "going" or "unknown".</summary>
    public sealed record Alarm(long CpuAlarmId, long AllStatesInfo, long Domain, long MessageType, long SequenceCounter, string Name, string State, long? Timestamp, long? AcknowledgeTimestamp, byte[] HmiInfo, List<byte[]> AssociatedValues, Dictionary<long, AlarmText> Texts) {}

    /// <summary>An alarm notification.</summary>
    public sealed record Notification(long SubscriptionId, int CreditTick, long SequenceNumber, int SubscriptionChangeCounter, long? Timestamp, List<Alarm> Alarms) {}

    /// <summary>A BLOB value: its root id (a type-safe BLOB's softdatatype) and bytes.</summary>
    internal sealed record Blob(long RootId, byte[] Value) {}

    /// <summary>
    /// Whether an alarm subscription may carry the domain filter and the text attributes: an
    /// S7-1200 refuses them with INVALID_AID (a CPU 1214C FW V4.2, s7commplus #173).
    /// </summary>
    internal static bool TextsAndDomainFilter(bool s71200Key, string? device) {
        if (s71200Key) {
            return false;
        }
        return device == null || !S7_1200_ORDER_NUMBER.IsMatch(device);
    }

    private static ByteWriter Attribute(ByteWriter output, long id, int datatype) {
        return output.U8(0xa3).VlqU32(id).U8(0).U8(datatype);
    }

    private static ByteWriter Wstring(ByteWriter output, string text) {
        byte[] bytes = text.JGetBytes(Encoding.UTF8);
        return output.VlqU32(bytes.Length).Bytes(bytes);
    }

    /// <summary>The alarm-subscription CreateObject (s7commplus <c>build_alarm_subscription_request</c>).</summary>
    public static byte[] SubscriptionRequest(long containerId, IEnumerable<long>? languageIds, IEnumerable<int>? domains,
            int creditLimit, bool textsAndDomainFilter) {
        if (creditLimit < -1 || creditLimit > 255) {
            throw new ArgumentException("credit limit must be -1 (unlimited) or between 0 and 255");
        }
        if (!textsAndDomainFilter && (languageIds != null || domains != null)) {
            throw new ArgumentException("this PLC refuses the alarm domain filter and text languages in an alarm "
                    + "subscription (s7commplus #173); pass no languages and no domains");
        }
        List<long> languages = languageIds == null ? [] : J.ListCopyOf(languageIds);
        List<int> filter = domains == null ? J.ListOf(0xffff) : J.ListCopyOf(domains);
        foreach (int domain in filter) {
            if (domain < 0 || domain > 0xffff) {
                throw new ArgumentException("alarm domains must be UInt16 values");
            }
        }
        foreach (long language in languages) {
            if (language < 0 || language > 0xffffffffL) {
                throw new ArgumentException("language IDs must be UInt32 values");
            }
        }
        ByteWriter output = new ByteWriter().U32(containerId).U8(0).U8(DataType.UDINT).VlqU32(0).U32(0);
        output.U8(0xa1).U32(SUBSCRIPTION_RELATION_ID).VlqU32(Protocol.Ids.CLASS_SUBSCRIPTION).VlqU32(0).VlqU32(0);
        Wstring(Attribute(output, Protocol.Ids.OBJECT_VARIABLE_TYPE_NAME, DataType.WSTRING), "Subscription_" + SUBSCRIPTION_RELATION_ID);
        Attribute(output, Protocol.Ids.SUBSCRIPTION_FUNCTION_CLASS_ID, DataType.USINT).U8(2);
        Attribute(output, Protocol.Ids.SUBSCRIPTION_MISSED_SENDINGS, DataType.UINT).U16(0);
        Attribute(output, Protocol.Ids.SUBSCRIPTION_SUBSYSTEM_ERROR, DataType.LINT).VlqU32(0);
        Attribute(output, Protocol.Ids.SUBSCRIPTION_ROUTE_MODE, DataType.USINT).U8(2);
        Attribute(output, Protocol.Ids.SUBSCRIPTION_ACTIVE, DataType.BOOL).U8(1);
        output.U8(0xa3).VlqU32(Protocol.Ids.SUBSCRIPTION_REFERENCE_LIST).U8(0x20).U8(DataType.UDINT).VlqU32(3)
                .VlqU32(0x80010000L).VlqU32(0).VlqU32(0);
        Attribute(output, Protocol.Ids.SUBSCRIPTION_CYCLE_TIME, DataType.UDINT).VlqU32(0);
        Attribute(output, SUBSCRIPTION_DELAY_TIME, DataType.UDINT).VlqU32(0);
        Attribute(output, Protocol.Ids.SUBSCRIPTION_DISABLED, DataType.USINT).U8(0);
        Attribute(output, Protocol.Ids.SUBSCRIPTION_COUNT, DataType.USINT).U8(0);
        Attribute(output, Protocol.Ids.SUBSCRIPTION_CREDIT_LIMIT, DataType.INT).U16(creditLimit & 0xffff);
        Attribute(output, Protocol.Ids.SUBSCRIPTION_TICKS, DataType.UINT).U16(0xffff);

        output.U8(0xa1).U32(REFERENCE_RELATION_ID).VlqU32(ALARM_SUBSCRIPTION_REF_CLASS_RID).VlqU32(0).VlqU32(0);
        Wstring(Attribute(output, Protocol.Ids.OBJECT_VARIABLE_TYPE_NAME, DataType.WSTRING), "S7pDriver_Alarming");
        Attribute(output, SUBSCRIPTION_REFERENCE_TRIGGER_MODE, DataType.USINT).U8(3);
        output.U8(0xa3).VlqU32(ALARM_SUBSCRIPTION_REF_ALARM_DOMAIN).U8(0x10).U8(DataType.UINT).VlqU32(10).Bytes(new byte[20]);
        if (textsAndDomainFilter) {
            output.U8(0xa3).VlqU32(ALARM_SUBSCRIPTION_REF_ALARM_DOMAIN_FILTER).U8(0x20).U8(DataType.UINT).VlqU32(filter.Size());
            foreach (int domain in filter) {
                output.U16(domain);
            }
            output.U8(0xa3).VlqU32(ALARM_SUBSCRIPTION_REF_TEXT_LANGUAGES).U8(0x20).U8(DataType.UDINT).VlqU32(languages.Size());
            foreach (long language in languages) {
                output.VlqU32(language);
            }
            Attribute(output, ALARM_SUBSCRIPTION_REF_SEND_TEXTS, DataType.BOOL).U8(1);
        }
        output.U8(0xa4).VlqU32(ALARM_SUBSCRIPTION_REF_ITS_ALARM_SUBSYSTEM).U32(NATIVE_THE_ALARM_SUBSYSTEM_RID);
        return output.U8(0xa2).U8(0xa2).U32(0).ToByteArray();
    }

    /// <summary>The EXPLORE of the alarm subsystem's current alarms.</summary>
    public static byte[] ExploreRequest() {
        long[] attributes = {ALARM_DAI_CPU_ALARM_ID, ALARM_DAI_ALL_STATES_INFO, ALARM_DAI_DOMAIN, ALARM_DAI_COMING, ALARM_DAI_GOING,
            ALARM_DAI_MESSAGE_TYPE, ALARM_DAI_HMI_INFO, Protocol.Ids.OBJECT_VARIABLE_TYPE_NAME, ALARM_DAI_SEQUENCE_COUNTER,
            ALARM_DAI_TEXTS};
        ByteWriter output = new ByteWriter().U32(NATIVE_THE_ALARM_SUBSYSTEM_RID).VlqU32(ALARM_SUBSYSTEM_UPDATE_RELEVANT_DAI)
                .Bytes(1, 1, 0, 0).VlqU32(attributes.Length);
        foreach (long attribute in attributes) {
            output.VlqU32(attribute);
        }
        return output.U32(0).U8(0).ToByteArray();
    }

    /// <summary>A bounds-checked cursor over a reply.</summary>
    private sealed class Cursor {
        internal byte[] data;
        internal int offset;

        internal Cursor(byte[] data, int offset) {
            this.data = data;
            this.offset = offset;
        }

        internal void Need(int n) {
            if (offset < 0 || n > data.Length - offset) {
                throw DecodeException.Invalid("alarm data truncated at offset " + offset);
            }
        }

        internal int U8() {
            Need(1);
            return data[offset++] & 0xff;
        }

        internal long Be(int n) {
            Need(n);
            long v = 0;
            for (int i = 0; i < n; i++) {
                v = v << 8 | data[offset + i];
            }
            offset += n;
            return v;
        }

        internal long Vlq() {
            Need(1);
            S7CommPlus.Vlq.Decoded d = S7CommPlus.Vlq.DecodeUInt32(data, offset);
            offset += d.Consumed;
            return d.Value;
        }

        internal long Vlq64() {
            Need(1);
            S7CommPlus.Vlq.Decoded d = S7CommPlus.Vlq.DecodeUInt64(data, offset);
            offset += d.Consumed;
            return d.Value;
        }

        internal long Svlq32() {
            Need(1);
            S7CommPlus.Vlq.Decoded d = S7CommPlus.Vlq.DecodeInt32(data, offset);
            offset += d.Consumed;
            return d.Value;
        }

        internal long Svlq64() {
            Need(1);
            S7CommPlus.Vlq.Decoded d = S7CommPlus.Vlq.DecodeInt64(data, offset);
            offset += d.Consumed;
            return d.Value;
        }

        internal byte[] Bytes(long n) {
            if (n < 0 || n > int.MaxValue) {
                throw DecodeException.Invalid("alarm data length out of range");
            }
            Need((int) n);
            byte[] output = J.CopyOfRange(data, offset, offset + (int) n);
            offset += (int) n;
            return output;
        }
    }

    private static Blob ReadBlob(Cursor input) {
        long root = input.Vlq();
        if (root > 1) {
            input.Need(8);
            input.offset += 8;
            long flags = input.Vlq();
            if (flags != 0x02 && flags != 0x03 && flags != 0x83) {
                throw DecodeException.Invalid(J.Format("unsupported type-safe BLOB flags 0x%x", flags));
            }
        }
        return new Blob(root, input.Bytes(input.Vlq()));
    }

    private static object Scalar(Cursor input, int datatype) {
        switch (datatype) {
            case DataType.NULL:
                return null;
            case DataType.BOOL:
                return input.U8() != 0;
            case DataType.USINT: case DataType.BYTE:
                return (long) input.U8();
            case DataType.SINT:
                return (long) (sbyte) input.U8();
            case DataType.UINT: case DataType.WORD:
                return input.Be(2);
            case DataType.INT:
                return (long) (short) input.Be(2);
            case DataType.UDINT: case DataType.AID:
                return input.Vlq();
            case DataType.DINT:
                return input.Svlq32();
            case DataType.ULINT:
                return input.Vlq64();
            case DataType.LINT: case DataType.TIMESPAN:
                return input.Svlq64();
            case DataType.DWORD: case DataType.RID:
                return input.Be(4);
            case DataType.LWORD: case DataType.TIMESTAMP:
                return input.Be(8);
            case DataType.REAL:
                return (double) BitConverter.Int32BitsToSingle((int) input.Be(4));
            case DataType.LREAL:
                return BitConverter.Int64BitsToDouble(input.Be(8));
            case DataType.WSTRING:
                return J.NewString(input.Bytes(input.Vlq()), Encoding.UTF8);
            case DataType.BLOB:
                return ReadBlob(input);
            case DataType.STRUCT: {
                Dictionary<long, object> members = new();
                members.Put(0L, input.Be(4));
                while (true) {
                    input.Need(1);
                    if (input.data[input.offset] == 0) {
                        input.offset++;
                        return members;
                    }
                    long id = input.Vlq();
                    members.Put(id, Value(input));
                }
            }
            default:
                throw DecodeException.Invalid(J.Format("unsupported alarm value datatype 0x%x", datatype));
        }
    }

    private static object Value(Cursor input) {
        int flags = input.U8();
        int datatype = input.U8();
        if (flags == 0x40) {
            Dictionary<long, object> values = new();
            for (long key = input.Vlq(); key != 0; key = input.Vlq()) {
                values.Put(key, Scalar(input, datatype));
            }
            return values;
        }
        if (flags == 0x10 || flags == 0x20) {
            long count = input.Vlq();
            List<object> values = new();
            for (long i = 0; i < count; i++) {
                values.Add(Scalar(input, datatype));
            }
            return values;
        }
        return Scalar(input, datatype);
    }

    private sealed record Obj(long RelationId, long ClassId, Dictionary<long, object> Attributes, List<Obj> Children) {}

    private static Obj ReadObj(Cursor input, int depth) {
        if (depth > 64) {
            throw DecodeException.Invalid("alarm objects nested too deeply");
        }
        if (input.U8() != 0xa1) {
            throw DecodeException.Invalid("expected an S7CommPlus object");
        }
        Obj obj = new Obj(input.Be(4), input.Vlq(), new(), new());
        input.Vlq();
        input.Vlq();
        while (input.offset < input.data.Length) {
            int tag = input.data[input.offset] & 0xff;
            if (tag == 0xa2) {
                input.offset++;
                return obj;
            } else if (tag == 0xa1) {
                obj.Children.Add(ReadObj(input, depth + 1));
            } else if (tag == 0xa3) {
                input.offset++;
                long id = input.Vlq();
                obj.Attributes.Put(id, Value(input));
            } else if (tag == 0xa4) {
                input.offset++;
                input.Vlq();
                input.Be(4);
            } else {
                throw DecodeException.Invalid(J.Format("unsupported object element 0x%x", tag));
            }
        }
        throw DecodeException.Invalid("unterminated S7CommPlus object");
    }

    private static List<Obj> Objects(Cursor input) {
        List<Obj> list = new();
        while (input.offset < input.data.Length && (input.data[input.offset] & 0xff) == 0xa1) {
            list.Add(ReadObj(input, 0));
        }
        return list;
    }

    private const long SDT_BOOL = 0x02000001L;
    private const long SDT_BYTE = 0x02000002L;
    private const long SDT_CHAR = 0x02000003L;
    private const long SDT_WORD = 0x02000004L;
    private const long SDT_INT = 0x02000005L;
    private const long SDT_DWORD = 0x02000006L;
    private const long SDT_DINT = 0x02000007L;
    private const long SDT_REAL = 0x02000008L;
    private const long SDT_STRING = 0x02000013L;
    private const long SDT_LREAL = 0x02000030L;
    private const long SDT_USINT = 0x02000034L;
    private const long SDT_UINT = 0x02000035L;
    private const long SDT_UDINT = 0x02000036L;
    private const long SDT_SINT = 0x02000037L;
    private const long SDT_WCHAR = 0x0200003dL;
    private const long SDT_WSTRING = 0x0200003eL;

    private static long Be(byte[] v, int from, int n) {
        if (v.Length < from + n) {
            throw new IndexOutOfRangeException();
        }
        long r = 0;
        for (int i = 0; i < n; i++) {
            r = r << 8 | v[from + i];
        }
        return r;
    }

    private static long Exact(byte[] v, int n) {
        if (v.Length != n) {
            throw new IndexOutOfRangeException();
        }
        return Be(v, 0, n);
    }

    /// <summary>An associated value by its softdatatype root id, or null when unknown or malformed.</summary>
    internal static object AssociatedValue(Blob blob) {
        long root = blob.RootId;
        byte[] v = blob.Value;
        try {
            if (root == SDT_STRING || (root >= 0x020a0000L && root <= 0x020affffL)) {
                int size = v[1] & 0xff;
                return J.NewString(v, 2, Math.Min(size, v.Length - 2), Encoding.Latin1);
            }
            if (root == SDT_WSTRING || (root >= 0x020b0000L && root <= 0x020bffffL)) {
                int size = (int) Be(v, 2, 2);
                return J.NewString(v, 4, Math.Min(2 * size, v.Length - 4), Encoding.BigEndianUnicode);
            }
            if (root == SDT_BOOL) {
                return v[0] != 0;
            }
            if (root == SDT_BYTE || root == SDT_USINT) {
                return (long) (v[0] & 0xff);
            }
            if (root == SDT_CHAR) {
                return J.NewString(v, 0, Math.Min(1, v.Length), Encoding.Latin1);
            }
            if (root == SDT_SINT) {
                return (long) (sbyte) Exact(v, 1);
            }
            if (root == SDT_WORD || root == SDT_UINT) {
                return Exact(v, 2);
            }
            if (root == SDT_INT) {
                return (long) (short) Exact(v, 2);
            }
            if (root == SDT_DWORD || root == SDT_UDINT) {
                return Exact(v, 4);
            }
            if (root == SDT_DINT) {
                return (long) (int) Exact(v, 4);
            }
            if (root == SDT_REAL) {
                return (double) BitConverter.Int32BitsToSingle((int) Exact(v, 4));
            }
            if (root == SDT_LREAL) {
                return BitConverter.Int64BitsToDouble(Exact(v, 8));
            }
            if (root == SDT_WCHAR) {
                return J.NewString(v, 0, Math.Min(2, v.Length), Encoding.BigEndianUnicode);
            }
        } catch (IndexOutOfRangeException) {
            return null;
        }
        return null;
    }

    /// <summary>Replaces <c>@&lt;index&gt;&lt;format&gt;@</c> tokens with the associated values, as Python's <c>%</c>.</summary>
    internal static string Interpolate(string text, List<Blob> values) {
        return ASSOCIATED_VALUE_TOKEN.Replace(text, m => {
            string replacement = m.Groups[0].Value;
            int index;
            try {
                index = J.ParseInt(m.Groups[1].Value);
            } catch (FormatException) {
                index = int.MaxValue;
            }
            if (index < values.Count) {
                object value = AssociatedValue(values[index]);
                if (value != null) {
                    try {
                        object arg = value is bool flag ? (flag ? "True" : "False") : value;
                        string format = m.Groups[2].Value;
                        if (format.JEndsWith("d") || format.JEndsWith("i")) {
                            format = format.JSubstring(0, format.Length - 1) + "d";
                            if (arg is double d) {
                                arg = (long) d;
                            }
                        } else if (format.JMatches(".*[eEfFgG]") && arg is long l) {
                            arg = (double) l;
                        }
                        if (format.JMatches(".*[xXo]") && arg is long negative && negative < 0) {
                            replacement = "-" + J.Format(format, -negative); // as Python
                        } else {
                            replacement = J.Format(format, arg);
                        }
                    } catch (Exception e) when (e is FormatException || e is InvalidCastException || e is IndexOutOfRangeException) {
                        replacement = m.Groups[0].Value;
                    }
                }
            }
            return replacement;
        });
    }

    private static Dictionary<long, AlarmText> Texts(object value, HashSet<long> languages, List<Blob> associated) {
        Dictionary<long, Dictionary<long, string>> grouped = new();
        if (value is not Dictionary<long, object> map) {
            return new Dictionary<long, AlarmText>();
        }
        foreach (KeyValuePair<long, object> e in map) {
            if (e.Value is not Blob blob) {
                continue;
            }
            long key = e.Key;
            long language = key >>> 16;
            long textId = key & 0xffff;
            if (languages != null && !languages.Contains(language)) {
                continue;
            }
            string text = Encoding.UTF8.GetString(blob.Value);
            if (!grouped.TryGetValue(language, out var byId)) {
                byId = new Dictionary<long, string>();
                grouped[language] = byId;
            }
            byId[textId] = Interpolate(text, associated);
        }
        Dictionary<long, AlarmText> result = new();
        foreach (KeyValuePair<long, Dictionary<long, string>> e in grouped.EntrySet()) {
            List<string> additional = new();
            for (long i = 3; i < 12; i++) {
                additional.Add(e.GetValue().GetOrDefault(i, ""));
            }
            result.Put(e.GetKey(), new AlarmText(e.GetKey(), e.GetValue().GetOrDefault(1L, ""), e.GetValue().GetOrDefault(2L, ""),
                    additional));
        }
        return result;
    }

    private static long Number(object value) {
        if (value is long l) {
            return l;
        }
        if (value is bool b) {
            return b ? 1 : 0;
        }
        if (value is double d) {
            return (long) d;
        }
        return 0;
    }

    private static Alarm ToAlarm(Obj obj, HashSet<long> languages) {
        Dictionary<long, object> attrs = obj.Attributes;
        long stateId = attrs.ContainsKey(ALARM_DAI_COMING) ? ALARM_DAI_COMING : ALARM_DAI_GOING;
        object stateValue = attrs.Get(stateId);
        long? timestamp = null;
        long? acknowledge = null;
        List<Blob> associated = new();
        if (stateValue is Dictionary<long, object> state) {
            if (state.Get(3475L) is long coming) {
                timestamp = coming;
            }
            if (state.Get(3646L) is long acknowledged) {
                acknowledge = acknowledged;
            }
            if (state.Get(3476L) is List<object> list) {
                foreach (object v in list) {
                    if (v is Blob) {
                        associated.Add((Blob) v);
                    }
                }
            }
        }
        object hmi = attrs.Get(ALARM_DAI_HMI_INFO);
        object name = attrs.Get(Protocol.Ids.OBJECT_VARIABLE_TYPE_NAME);
        List<byte[]> associatedValues = new();
        foreach (Blob b in associated) {
            associatedValues.Add(b.Value);
        }
        string stateName = stateValue == null ? "unknown" : stateId == ALARM_DAI_COMING ? "coming" : "going";
        return new Alarm(Number(attrs.Get(ALARM_DAI_CPU_ALARM_ID)), Number(attrs.Get(ALARM_DAI_ALL_STATES_INFO)),
                Number(attrs.Get(ALARM_DAI_DOMAIN)), Number(attrs.Get(ALARM_DAI_MESSAGE_TYPE)),
                Number(attrs.Get(ALARM_DAI_SEQUENCE_COUNTER)), name == null ? "" : name.ToString(), stateName, timestamp, acknowledge,
                hmi is Blob ? ((Blob) hmi).Value : new byte[0], J.ListCopyOf(associatedValues),
                Texts(attrs.Get(ALARM_DAI_TEXTS), languages, associated));
    }

    private static List<Alarm> ToAlarms(List<Obj> objects, IEnumerable<long>? languageIds) {
        HashSet<long> languages = languageIds == null ? null : J.SetCopyOf(languageIds);
        List<Alarm> result = new();
        foreach (Obj obj in objects) {
            if (obj.ClassId == ALARM_DAI_CLASS_RID) {
                result.Add(ToAlarm(obj, languages));
            }
        }
        return result;
    }

    /// <summary>The alarms of an alarm EXPLORE reply, with texts in <c>languageIds</c> (all when null).</summary>
    public static List<Alarm> ParseExplore(byte[] reply, IEnumerable<long>? languageIds) {
        int offset = Replies.CheckReturnValue(reply, "Alarm browse");
        try {
            Cursor input = new Cursor(reply, offset);
            if (offset + 4 > reply.Length) {
                throw DecodeException.Invalid("alarm browse response is truncated");
            }
            input.offset += 4; // ExploreId
            while (input.offset < reply.Length && (reply[input.offset] & 0xff) != 0xa1) {
                input.Vlq(); // the IntegrityId of V2+ replies
            }
            return ToAlarms(Objects(input), languageIds);
        } catch (Exception e) when (e is not S7CommPlusException) {
            throw new S7CommPlusException("Alarm browse response is truncated or malformed: " + e.Message, e);
        }
    }

    /// <summary>An alarm notification (from its opcode on).</summary>
    public static Notification ParseNotification(byte[] data, IEnumerable<long>? languageIds) {
        try {
            Cursor input = new Cursor(data, 0);
            if (input.U8() != Protocol.OPCODE_NOTIFICATION) {
                throw DecodeException.Invalid("expected an S7CommPlus notification opcode");
            }
            long subscriptionId = input.Be(4);
            input.Be(6);
            int creditTick = input.U8();
            long sequence = input.Vlq();
            input.Need(1);
            int changeCounter = data[input.offset] & 0xff;
            long? timestamp = null;
            if (changeCounter != 0) {
                input.offset++;
            } else {
                timestamp = input.Be(8);
                changeCounter = input.U8();
            }
            if (input.offset < data.Length && data[input.offset] != 0) {
                throw DecodeException.Invalid("mixed data/alarm notifications are not supported");
            }
            input.offset++;
            List<Alarm> alarms = [];
            if (input.offset < data.Length && data[input.offset] != 0) {
                long alarmSubscriptionId = input.Be(4);
                input.Be(2);
                int rv = input.U8();
                if (rv != 0x81) {
                    throw DecodeException.Invalid(J.Format("unsupported alarm notification return value 0x%x", rv));
                }
                alarms = ToAlarms(Objects(input), languageIds);
                if (subscriptionId == 0) {
                    subscriptionId = alarmSubscriptionId;
                }
            }
            return new Notification(subscriptionId, creditTick, sequence, changeCounter, timestamp, J.ListCopyOf(alarms));
        } catch (Exception e) when (e is not S7CommPlusException) {
            throw new S7CommPlusException("Alarm notification is truncated or malformed: " + e.Message, e);
        }
    }
}
