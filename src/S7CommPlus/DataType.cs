using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;

/// <summary>S7CommPlus wire datatypes (the second byte of a PValue).</summary>
internal static class DataType {

    public const int NULL = 0x00;
    public const int BOOL = 0x01;
    public const int USINT = 0x02;
    public const int UINT = 0x03;
    public const int UDINT = 0x04;
    public const int ULINT = 0x05;
    public const int SINT = 0x06;
    public const int INT = 0x07;
    public const int DINT = 0x08;
    public const int LINT = 0x09;
    public const int BYTE = 0x0a;
    public const int WORD = 0x0b;
    public const int DWORD = 0x0c;
    public const int LWORD = 0x0d;
    public const int REAL = 0x0e;
    public const int LREAL = 0x0f;
    public const int TIMESTAMP = 0x10;
    public const int TIMESPAN = 0x11;
    public const int RID = 0x12;
    public const int AID = 0x13;
    public const int BLOB = 0x14;
    public const int WSTRING = 0x15;
    public const int VARIANT = 0x16;
    public const int STRUCT = 0x17;
    public const int S7STRING = 0x19;

    /// <summary>
    /// The size of an array element of a fixed-size datatype, or 0 when arrays of it are not
    /// accepted (as <c>arrayElementSize</c> in s7commplus-lean <c>Tree.lean</c>).
    /// </summary>
    public static int ArrayElementSize(int datatype) {
        switch (datatype) {
            case BOOL: case USINT: case BYTE: case SINT:
                return 1;
            case UINT: case WORD: case INT:
                return 2;
            case REAL: case RID:
                return 4;
            case LREAL: case TIMESTAMP:
                return 8;
            default:
                return 0;
        }
    }
}
