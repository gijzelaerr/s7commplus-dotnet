using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>
/// PLC software datatype ids (the type of a browsed tag, not the PValue wire type), as
/// s7commplus <c>typeinfo.Softdatatype</c> lists them, with the PValue type each is read as
/// and the form <c>write_tags</c> sends (s7commplus <c>catalog._WIRE_TYPES</c> and
/// <c>_WRITE_FORMS</c>).
/// </summary>
internal static class Softdatatype {

    public const int BOOL = 1;
    public const int CHAR = 3;
    public const int STRING = 19;
    public const int POINTER = 20;
    public const int ANY = 22;
    public const int BBOOL = 40;
    public const int WSTRING = 62;
    public const int DTL = 67;
    public const int REMOTE = 96;

    /// <summary>
    /// One datatype: its name, whether browse lists it as a tag, its PValue type (-1: none) and
    /// the PValue type writes send (-1: not writable), as an array of that element when
    /// <c>writeArray</c>.
    /// </summary>
    public sealed record Entry(int Id, string Name, bool Leaf, int WireType, int WriteType, bool WriteArray) {}

    private static readonly Dictionary<int, Entry> ENTRIES = new();

    private static void Add(int id, string name, bool leaf, int wireType, int writeType, bool writeArray) {
        ENTRIES.Put(id, new Entry(id, name, leaf, wireType, writeType, writeArray));
    }

    static Softdatatype() {
        Add(0, "VOID", false, -1, -1, false);
        Add(1, "BOOL", true, 1, 1, false);
        Add(2, "BYTE", true, 10, 10, false);
        Add(3, "CHAR", true, 10, 2, false);
        Add(4, "WORD", true, 11, 11, false);
        Add(5, "INT", true, 7, 7, false);
        Add(6, "DWORD", true, 12, 12, false);
        Add(7, "DINT", true, 8, 8, false);
        Add(8, "REAL", true, 14, 14, false);
        Add(9, "DATE", true, 3, 3, false);
        Add(10, "TIMEOFDAY", true, 4, 4, false);
        Add(11, "TIME", true, 8, 8, false);
        Add(12, "S5TIME", true, 11, 11, false);
        Add(14, "DATEANDTIME", true, 16, 2, true);
        Add(15, "INTERNETTIME", false, -1, -1, false);
        Add(16, "ARRAY", false, -1, -1, false);
        Add(17, "STRUCT", false, -1, -1, false);
        Add(18, "ENDSTRUCT", false, -1, -1, false);
        Add(19, "STRING", true, 25, 2, true);
        Add(20, "POINTER", true, -1, -1, false);
        Add(21, "MULTIFB", false, -1, -1, false);
        Add(22, "ANY", true, -1, -1, false);
        Add(23, "BLOCKFB", false, -1, -1, false);
        Add(24, "BLOCKFC", false, -1, -1, false);
        Add(25, "BLOCKDB", false, -1, -1, false);
        Add(26, "BLOCKSDB", false, -1, -1, false);
        Add(28, "COUNTER", false, -1, -1, false);
        Add(29, "TIMER", false, -1, -1, false);
        Add(40, "BBOOL", true, 1, 1, false);
        Add(48, "LREAL", true, 15, 15, false);
        Add(49, "ULINT", true, 5, 5, false);
        Add(50, "LINT", true, 9, 9, false);
        Add(51, "LWORD", true, 13, 13, false);
        Add(52, "USINT", true, 2, 2, false);
        Add(53, "UINT", true, 3, 3, false);
        Add(54, "UDINT", true, 4, 4, false);
        Add(55, "SINT", true, 6, 6, false);
        Add(61, "WCHAR", true, 3, 3, false);
        Add(62, "WSTRING", true, 21, 3, true);
        Add(63, "VARIANT", false, -1, -1, false);
        Add(64, "LTIME", true, 17, 17, false);
        Add(65, "LTOD", true, 5, 5, false);
        Add(66, "LDT", true, 16, 16, false);
        Add(67, "DTL", false, -1, -1, false);
        Add(96, "REMOTE", false, -1, -1, false);
        Add(128, "AOMIDENT", true, 12, 12, false);
        Add(129, "EVENT_ANY", true, 12, 12, false);
        Add(130, "EVENT_ATT", true, 12, 12, false);
        Add(134, "EVENT_HWINT", true, 12, 12, false);
        Add(144, "HW_ANY", true, 11, 11, false);
        Add(145, "HW_IOSYSTEM", true, 11, 11, false);
        Add(146, "HW_DPMASTER", true, 11, 11, false);
        Add(147, "HW_DEVICE", true, 11, 11, false);
        Add(148, "HW_DPSLAVE", true, 11, 11, false);
        Add(149, "HW_IO", true, 11, 11, false);
        Add(150, "HW_MODULE", true, 11, 11, false);
        Add(151, "HW_SUBMODULE", true, 11, 11, false);
        Add(152, "HW_HSC", true, 11, 11, false);
        Add(153, "HW_PWM", true, 11, 11, false);
        Add(154, "HW_PTO", true, 11, 11, false);
        Add(155, "HW_INTERFACE", true, 11, 11, false);
        Add(156, "HW_IEPORT", true, 11, 11, false);
        Add(160, "OB_ANY", true, 7, 7, false);
        Add(161, "OB_DELAY", true, 7, 7, false);
        Add(162, "OB_TOD", true, 7, 7, false);
        Add(163, "OB_CYCLIC", true, 7, 7, false);
        Add(164, "OB_ATT", true, 7, 7, false);
        Add(168, "CONN_ANY", true, 11, 11, false);
        Add(169, "CONN_PRG", true, 11, 11, false);
        Add(170, "CONN_OUC", true, 11, 11, false);
        Add(171, "CONN_R_ID", true, 12, 12, false);
        Add(173, "PORT", true, 3, 3, false);
        Add(174, "RTM", true, 3, 3, false);
        Add(175, "PIP", true, 3, 3, false);
        Add(192, "OB_PCYCLE", true, 7, 7, false);
        Add(193, "OB_HWINT", true, 7, 7, false);
        Add(195, "OB_DIAG", true, 7, 7, false);
        Add(196, "OB_TIMEERROR", true, 7, 7, false);
        Add(197, "OB_STARTUP", true, 7, 7, false);
        Add(200, "OPC_UA_LOCALIZEDTEXTENCODINGMASK", true, 10, 10, false);
        Add(201, "OPC_UA_BYTESTRINGACTUALLENGTH", true, 4, 4, false);
        Add(208, "DB_ANY", true, 3, 3, false);
        Add(209, "DB_WWW", true, 3, 3, false);
        Add(210, "DB_DYN", true, 3, 3, false);
    }

    /// <summary>The datatype, or null for an id s7commplus does not know.</summary>
    public static Entry Get(int id) {
        return ENTRIES.Get(id);
    }

    /// <summary>The datatype's name, or its decimal id when unknown (as s7commplus Browse() reports it).</summary>
    public static string Name(int id) {
        Entry entry = ENTRIES.Get(id);
        return entry == null ? J.LongToString(id) : entry.Name;
    }

    /// <summary>Whether browse lists a member of this type as a tag.</summary>
    public static bool IsLeaf(int id) {
        Entry entry = ENTRIES.Get(id);
        return entry != null && entry.Leaf;
    }

    /// <summary>
    /// An element's byte stride (s7commplus <c>typeinfo.datatype_size</c>); <c>stringLength</c>
    /// is only used for STRING and WSTRING.
    /// </summary>
    public static int Size(int id, int stringLength) {
        switch (id) {
            case 1: case 2: case 3: case 52: case 55: case 40: case 200:
                return 1;
            case 4: case 5: case 53: case 9: case 12: case 61:
            case 144: case 145: case 146: case 147: case 148: case 149: case 150: case 151: case 152: case 153:
            case 154: case 155: case 156: case 160: case 161: case 162: case 163: case 164: case 168: case 169:
            case 170: case 173: case 174: case 175: case 192: case 193: case 195: case 196: case 197:
            case 208: case 209: case 210:
                return 2;
            case 6: case 7: case 8: case 10: case 11: case 54: case 128: case 129: case 130: case 134: case 171: case 201:
                return 4;
            case 48: case 49: case 50: case 51: case 14: case 64: case 65: case 66:
                return 8;
            case DTL:
                return 12;
            case POINTER:
                return 6;
            case ANY: case REMOTE:
                return 10;
            case STRING:
                return stringLength + 2;
            case WSTRING:
                return 2 * (stringLength + 2);
            default:
                return 0;
        }
    }
}
