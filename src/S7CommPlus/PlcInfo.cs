using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>
/// The CPU's operating state, identification (I&amp;amp;M records and module name) and clock, without
/// I/O: ports of s7commplus <c>_parse_cpu_state</c>, <c>_build_set_operating_state_payload</c>
/// and <c>identification.py</c> (TIA Portal V21 captures of a CPU 1211C FW V4.5.2 and a CPU
/// 1512SP F-1 PN FW V1.8.4).
/// </summary>
internal static class PlcInfo {
    private static readonly Logger LOG = Logger.GetLogger(typeof(PlcInfo));


    internal const long NATIVE_THE_IM_DATA_RID = 49;
    internal const long NATIVE_THE_CPU_COMMON_RID = 50;
    internal const long IM0_DATA = 3753;
    internal const long IM1_DATA = 4063;
    internal const long IM2_DATA = 4064;
    internal const long IM3_DATA = 4065;
    internal const long CPU_COMMON_TIME = 2421;
    internal const long CPU_EXEC_UNIT_EXECUTING = 8064;
    internal const long CPU_EXEC_UNIT_OPERATING_MODE = 8065;
    internal const long CPU_EXEC_UNIT_OPERATING_STATE_STRUCT = 2237;
    internal const long CPU_EXEC_UNIT_OPERATING_STATE_STRUCT_ID = 3481;
    internal const long CPU_EXEC_UNIT_OPERATING_STATE = 3486;
    internal const long CPU_EXEC_UNIT_OPERATING_STATE_REQ = 2167;
    /// <summary>OperatingState codes seen on PLCSIM Advanced (CPU 1511, FW V2.9).</summary>
    internal const long OPERATING_STATE_RUN = 8;
    internal const long OPERATING_STATE_STOP = 4;

    /// <summary>The values <c>requestOperatingState</c> sends (s7commplus <c>OperatingStateRequest</c>).</summary>
    public const int STOP = 1;
    public const int RESET_RETENTIVE = 2;
    public const int RUN = 3;
    public const int RUN_REDUNDANT = 4;

    /// <summary>What the CPU reports about itself; a field is null when the PLC refused the read it comes from.</summary>
    public sealed record Identification(string OrderNumber, string SerialNumber, int? HardwareRevision, string Firmware, string PlantDesignation, string Location, string InstallationDate, string AdditionalInformation, string ModuleName) {}

    private static bool ScalarFlags(int flags) {
        return flags == 0 || flags == 0x80;
    }

    /// <summary>
    /// "RUN", "STOP" or "UNKNOWN" from an EXPLORE of theCPUexecUnit: the OperatingState member of
    /// struct 0xD99 when present, else the cycle attributes 0x1F80/0x1F81 (1/7 in RUN, 0/0 in STOP).
    /// </summary>
    public static string ParseCpuState(byte[] reply) {
        HashSet<long> codes = new();
        Dictionary<long, HashSet<long>> values = new();
        values.Put(CPU_EXEC_UNIT_EXECUTING, new());
        values.Put(CPU_EXEC_UNIT_OPERATING_MODE, new());
        int offset = 0;
        while (offset < reply.Length) {
            int found = -1;
            for (int i = offset; i < reply.Length; i++) {
                if ((reply[i] & 0xff) == 0xa3) {
                    found = i;
                    break;
                }
            }
            if (found < 0) {
                break;
            }
            offset = found + 1;
            Vlq.Decoded id;
            try {
                id = Vlq.DecodeUInt32(reply, offset);
            } catch (Exception e) when (e is not S7CommPlusException) {
                continue;
            }
            int valueOffset = offset + id.Consumed;
            if (id.Value == CPU_EXEC_UNIT_OPERATING_STATE_STRUCT) {
                long? code = OperatingStateStruct(reply, valueOffset);
                if (code != null) {
                    codes.Add(code.Value);
                }
                continue;
            }
            HashSet<long> set = values.Get(id.Value);
            if (set == null) {
                continue;
            }
            if (valueOffset + 4 > reply.Length || !ScalarFlags(reply[valueOffset] & 0xff) || (reply[valueOffset + 1] & 0xff) != DataType.UINT) {
                continue;
            }
            set.Add((long) ((reply[valueOffset + 2] & 0xff) << 8 | (reply[valueOffset + 3] & 0xff)));
        }
        if (codes.Count != 0) {
            if (codes.SetEquals(J.SetOf(OPERATING_STATE_RUN))) {
                return "RUN";
            }
            if (codes.SetEquals(J.SetOf(OPERATING_STATE_STOP))) {
                return "STOP";
            }
            return "UNKNOWN";
        }
        HashSet<long> executing = values.Get(CPU_EXEC_UNIT_EXECUTING);
        HashSet<long> mode = values.Get(CPU_EXEC_UNIT_OPERATING_MODE);
        if (executing.SetEquals(J.SetOf(1L)) && mode.SetEquals(J.SetOf(7L))) {
            return "RUN";
        }
        if (executing.SetEquals(J.SetOf(0L)) && mode.SetEquals(J.SetOf(0L))) {
            return "STOP";
        }
        return "UNKNOWN";
    }

    private static long? OperatingStateStruct(byte[] reply, int offset) {
        if (offset + 6 > reply.Length || reply[offset] != 0 || (reply[offset + 1] & 0xff) != DataType.STRUCT) {
            return null;
        }
        long structId = (reply[offset + 2] & 0xffL) << 24 | (reply[offset + 3] & 0xffL) << 16 | (reply[offset + 4] & 0xffL) << 8
                | (reply[offset + 5] & 0xffL);
        if (structId != CPU_EXEC_UNIT_OPERATING_STATE_STRUCT_ID) {
            return null;
        }
        offset += 6;
        try {
            while (offset < reply.Length && reply[offset] != 0) {
                Vlq.Decoded member = Vlq.DecodeUInt32(reply, offset);
                offset += member.Consumed;
                if (offset + 2 > reply.Length) {
                    return null;
                }
                int flags = reply[offset] & 0xff;
                int datatype = reply[offset + 1] & 0xff;
                if (member.Value == CPU_EXEC_UNIT_OPERATING_STATE) {
                    if (!ScalarFlags(flags) || datatype != DataType.DINT || offset + 2 >= reply.Length) {
                        return null;
                    }
                    return Vlq.DecodeInt32(reply, offset + 2).Value;
                }
                offset += RawValues.Decode(reply, offset).Consumed;
            }
        } catch (Exception e) when (e is not S7CommPlusException) {
            return null;
        }
        return null;
    }

    /// <summary>The SetVariable of CPUexecUnit.OperatingStateREQ (a DINT), which a CPU 1512C-1 PN FW V2.9 accepted.</summary>
    public static byte[] OperatingStatePayload(int state) {
        byte[] value = new ByteWriter().U8(0).U8(DataType.DINT).VlqI32(state).ToByteArray();
        return Requests.SetVariablePayload(Protocol.Ids.NATIVE_THE_CPU_EXEC_UNIT_RID, CPU_EXEC_UNIT_OPERATING_STATE_REQ, value);
    }

    /// <summary>The reads of the identification: I&amp;amp;M0 to I&amp;amp;M3 on object 49, then the module name on theCPUcommon.</summary>
    public static Dictionary<long, byte[]> IdentificationReads() {
        Dictionary<long, byte[]> reads = new();
        foreach (long address in new long[] {IM0_DATA, IM1_DATA, IM2_DATA, IM3_DATA}) {
            reads.Put(address, Requests.GetVarSubstreamedPayload(NATIVE_THE_IM_DATA_RID, address));
        }
        reads.Put(Protocol.Ids.OBJECT_VARIABLE_TYPE_NAME,
                Requests.GetVarSubstreamedPayload(NATIVE_THE_CPU_COMMON_RID, Protocol.Ids.OBJECT_VARIABLE_TYPE_NAME));
        return reads;
    }

    /// <summary>A GetVarSubStreamed reply's datatype and raw value (BLOB data, WString UTF-8, Timestamp bytes).</summary>
    internal sealed record Variable(int Datatype, byte[] Value) {}

    internal static Variable ParseVariableReply(byte[] reply, string operation) {
        int offset = Replies.CheckReturnValue(reply, operation);
        try {
            bool direct = offset + 2 <= reply.Length && reply[offset] == 0 && IsReplyType(reply[offset + 1] & 0xff);
            if (!direct && offset < reply.Length && reply[offset] == 0) {
                offset++;
            }
            if (offset + 2 > reply.Length) {
                throw DecodeException.Invalid("missing PValue header");
            }
            int datatype = reply[offset + 1] & 0xff;
            return new Variable(datatype, RawValues.Decode(reply, offset).Bytes);
        } catch (Exception e) when (e is not S7CommPlusException) {
            throw new S7CommPlusException("Malformed " + operation + " reply: " + e.Message, e);
        }
    }

    private static bool IsReplyType(int datatype) {
        return datatype == DataType.BLOB || datatype == DataType.WSTRING || datatype == DataType.TIMESTAMP;
    }

    private static string Text(byte[] record, int start, int length) {
        string s = J.NewString(record, start, length, Encoding.ASCII);
        int b = 0;
        int e = s.Length;
        while (b < e && (s[b] == ' ' || s[b] == 0)) {
            b++;
        }
        while (e > b && (s[e - 1] == ' ' || s[e - 1] == 0)) {
            e--;
        }
        return s.JSubstring(b, e);
    }

    private static void CheckRecord(byte[] record, int blockType, int size) {
        if (record.Length < size) {
            throw new S7CommPlusException(J.Format("Malformed identification reply: I&M record 0x%04X is %d bytes, expected at least %d",
                    blockType, record.Length, size));
        }
        int found = (record[0] & 0xff) << 8 | (record[1] & 0xff);
        if (found != blockType) {
            throw new S7CommPlusException(J.Format("Malformed identification reply: expected I&M block type 0x%04X, got 0x%04X",
                    blockType, found));
        }
    }

    /// <summary>Decodes the replies to <c>IdentificationReads</c>, keyed the same way; a refused read or an empty I&amp;M1 to I&amp;M3
    /// record, which a CPU with no project loaded returns, leaves its fields null.</summary>
    public static Identification DecodeIdentification(Dictionary<long, byte[]> replies) {
        Dictionary<long, byte[]> records = new();
        string moduleName = null;
        foreach (KeyValuePair<long, byte[]> e in replies.EntrySet()) {
            bool name = e.GetKey() == Protocol.Ids.OBJECT_VARIABLE_TYPE_NAME;
            string what = name ? "module name" : "I&M record " + e.GetKey();
            Variable v;
            try {
                v = ParseVariableReply(e.GetValue(), "Read of the " + what);
            } catch (S7CommPlusReturnValueException refused) {
                LOG.Info(refused.Message);
                continue;
            }
            if (name) {
                if (v.Datatype != DataType.WSTRING) {
                    throw new S7CommPlusException(J.Format("Malformed identification reply: expected the module name as a WString, got datatype 0x%02X", v.Datatype));
                }
                moduleName = J.NewString(v.Value, Encoding.UTF8);
            } else if (v.Datatype != DataType.BLOB) {
                throw new S7CommPlusException(J.Format("Malformed identification reply: expected the %s as a BLOB, got datatype 0x%02X", what, v.Datatype));
            } else if (v.Value.Length == 0 && e.GetKey() != IM0_DATA) {
                LOG.Info("The " + what + " is empty");
            } else {
                records.Put(e.GetKey(), v.Value);
            }
        }
        string order = null;
        string serial = null;
        int? hardware = null;
        string firmware = null;
        byte[] im0 = records.Get(IM0_DATA);
        if (im0 != null) {
            CheckRecord(im0, 0x0020, 60);
            order = Text(im0, 8, 20);
            serial = Text(im0, 28, 16);
            hardware = (im0[44] & 0xff) << 8 | (im0[45] & 0xff);
            int prefix = im0[46] & 0xff;
            if ("VRPUT".JIndexOf(prefix) < 0) {
                throw new S7CommPlusException(J.Format("Malformed identification reply: unknown firmware revision prefix 0x%02X", prefix));
            }
            firmware = J.ValueOf((char) prefix) + (im0[47] & 0xff) + "." + (im0[48] & 0xff) + "." + (im0[49] & 0xff);
        }
        string plant = null;
        string location = null;
        byte[] im1 = records.Get(IM1_DATA);
        if (im1 != null) {
            CheckRecord(im1, 0x0021, 60);
            plant = Text(im1, 6, 32);
            location = Text(im1, 38, 22);
        }
        string date = null;
        byte[] im2 = records.Get(IM2_DATA);
        if (im2 != null) {
            CheckRecord(im2, 0x0022, 22);
            date = Text(im2, 6, 16);
        }
        string additional = null;
        byte[] im3 = records.Get(IM3_DATA);
        if (im3 != null) {
            CheckRecord(im3, 0x0023, 60);
            additional = Text(im3, 6, 54);
        }
        return new Identification(order, serial, hardware, firmware, plant, location, date, additional, moduleName);
    }

    /// <summary>The GetVarSubStreamed of the PLC clock.</summary>
    public static byte[] ClockReadPayload() {
        return Requests.GetVarSubstreamedPayload(NATIVE_THE_CPU_COMMON_RID, CPU_COMMON_TIME);
    }

    /// <summary>The PLC clock from its reply: nanoseconds since 1970 UTC, kept to the nanosecond.</summary>
    public static DateTimeOffset ClockFromReply(byte[] reply) {
        Variable v = ParseVariableReply(reply, "Read of the PLC time");
        if (v.Datatype != DataType.TIMESTAMP || v.Value.Length != 8) {
            throw new S7CommPlusException(J.Format("Malformed PLC time reply: expected an 8-byte Timestamp, got datatype 0x%02X with %d bytes",
                    v.Datatype, v.Value.Length));
        }
        long ns = 0;
        foreach (byte b in v.Value) {
            ns = ns << 8 | b;
        }
        return DateTimeOffset.UnixEpoch.AddTicks((long)((ulong)ns / 100));
    }

    /// <summary>The SetVariable that sets the PLC clock, as TIA sends it.</summary>
    public static byte[] ClockWritePayload(DateTimeOffset value) {
        if (value < DateTimeOffset.UnixEpoch) {
            throw new ArgumentException("the PLC time must be from 1970-01-01 UTC on, got " + value);
        }
        long ns;
        try {
            ns = checked((value.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) * 100);
        } catch (OverflowException e) {
            throw new ArgumentException("the PLC time is out of range: " + value, e);
        }
        byte[] pvalue = new ByteWriter().U8(0).U8(DataType.TIMESTAMP).U64(ns).ToByteArray();
        return Requests.SetVariablePayload(NATIVE_THE_CPU_COMMON_RID, CPU_COMMON_TIME, pvalue);
    }

    internal static byte[] Copy(byte[] data) {
        return J.CopyOf(data, data.Length);
    }
}
