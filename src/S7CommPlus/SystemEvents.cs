using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;

/// <summary>SystemEvent frames (version <c>0xFE</c>): fatal ones raise, others are skipped (s7commplus <c>_check_system_event</c>).</summary>
static class SystemEvents {

    internal const long RETURN_VALUE_ID = 40305;

    private static int ScalarSize(int datatype) {
        switch (datatype) {
            case DataType.BOOL: case DataType.USINT: case DataType.SINT: case DataType.BYTE:
                return 1;
            case DataType.UINT: case DataType.INT: case DataType.WORD:
                return 2;
            case DataType.UDINT: case DataType.DINT: case DataType.DWORD: case DataType.REAL: case DataType.RID:
            case DataType.AID:
                return 4;
            case DataType.ULINT: case DataType.LINT: case DataType.LWORD: case DataType.LREAL: case DataType.TIMESTAMP:
            case DataType.TIMESPAN:
                return 8;
            default:
                return -1;
        }
    }

    private static long U32(byte[] p, int offset) {
        return ((p[offset] & 0xffL) << 24) | ((p[offset + 1] & 0xffL) << 16) | ((p[offset + 2] & 0xffL) << 8) | (p[offset + 3] & 0xffL);
    }

    /// <summary>The fixed-width return value of an event, or null when it carries none.</summary>
    internal static long? ReturnValue(byte[] p) {
        if (p.Length < 16) {
            throw new S7CommPlusException("Malformed S7CommPlus SystemEvent: " + ByteWriter.Hex(p));
        }
        if (p.Length == 16 || p.Length < 20 || U32(p, 16) != DataType.STRUCT) {
            return null;
        }
        if (p.Length < 24) {
            throw new S7CommPlusException("Malformed S7CommPlus SystemEvent Struct: " + ByteWriter.Hex(p));
        }
        int offset = 24;
        while (offset + 4 <= p.Length) {
            long member = U32(p, offset);
            offset += 4;
            if (member == 0) {
                break;
            }
            if (offset + 4 > p.Length) {
                throw new S7CommPlusException("Malformed S7CommPlus SystemEvent member: " + ByteWriter.Hex(p));
            }
            int flags = p[offset + 1] & 0xff;
            int datatype = p[offset + 3] & 0xff;
            offset += 4;
            if (flags != 0) {
                throw new S7CommPlusException("Unsupported S7CommPlus SystemEvent member flags: " + ByteWriter.Hex(p));
            }
            int size = ScalarSize(datatype);
            if (size < 0 || offset + size > p.Length) {
                throw new S7CommPlusException("Unsupported or truncated S7CommPlus SystemEvent datatype: " + ByteWriter.Hex(p));
            }
            if (member == RETURN_VALUE_ID) {
                if (datatype != DataType.LINT) {
                    throw new S7CommPlusException("Malformed S7CommPlus SystemEvent ReturnValue: " + ByteWriter.Hex(p));
                }
                long value = 0;
                for (int i = 0; i < 8; i++) {
                    value = (value << 8) | p[offset + i];
                }
                return value;
            }
            offset += size;
        }
        throw new S7CommPlusException("S7CommPlus SystemEvent Struct has no ReturnValue: " + ByteWriter.Hex(p));
    }

    internal static void Check(byte[] payload) {
        long? value = ReturnValue(payload);
        if (value != null && value < 0) {
            throw new S7CommPlusException("Fatal S7CommPlus SystemEvent return_value=" + value + ": " + ByteWriter.Hex(payload));
        }
    }
}
