using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>
/// Password legitimation: the replies a client reads (challenge, protection level) and the
/// exchange a PLC's firmware expects, as s7commplus-lean <c>Legitimation.lean</c> and
/// <c>TlsLegitimation.lean</c> define them (ported there from s7commplus <c>legitimation.py</c>,
/// <c>_session_core.py</c> and <c>_handshake.py</c>).
/// </summary>
internal static class Legitimation {

    /// <summary>The legitimation exchange a firmware expects.</summary>
    public enum Mode {
        /// <summary>SHA-1(password) XOR challenge, to address 304.</summary>
        LEGACY,
        /// <summary>An AES-256-CBC encrypted struct under the TLS OMS secret, to address 1846.</summary>
        NEW,
    }

    /// <summary>The mode's name as s7commplus spells it.</summary>
    public static string WireName(this Mode mode) => mode == Mode.LEGACY ? "legacy" : "new";

    internal delegate bool HeaderTest(int flags, int datatype);

    /// <summary>
    /// Where a value starts after a return value: right there when a flags and datatype byte
    /// that <c>header</c> accepts are there, else after a zero marker.
    /// </summary>
    private static void ValueStart(HeaderTest header, ByteReader input) {
        int start = input.Offset;
        if (input.Remaining() < 2) {
            return;
        }
        int flags = input.Data[start] & 0xff;
        int datatype = input.Data[start + 1] & 0xff;
        if (!header(flags, datatype) && flags == 0) {
            input.Seek(start + 1);
        }
    }

    private static void CheckReturnValue(ByteReader input, string what) {
        long returnValue = input.VlqU64();
        if (returnValue != 0) {
            throw new DecodeException(DecodeError.RemoteFailure,
                    what + " failed with return value 0x" + J.ToHexString(returnValue).ToUpperInvariant());
        }
    }

    /// <summary>
    /// The challenge in a GetVarSubstreamed reply: the return value, an optional zero marker, then
    /// a BLOB or a USINT array.
    /// </summary>
    public static byte[] DecodeChallenge(byte[] payload) {
        ByteReader input = new ByteReader(payload);
        CheckReturnValue(input, "GetVarSubstreamed");
        ValueStart((flags, datatype) => datatype == 0x14 || (datatype == 0x02 && (flags & 0x10) != 0), input);
        int flags = input.U8();
        int datatype = input.U8();
        if (datatype == 0x14) {
            input.VlqU32();
        } else if (!(datatype == 0x02 && (flags & 0x10) != 0)) {
            throw DecodeException.Invalid("unexpected challenge value flags " + flags + " type " + datatype);
        }
        long length = input.VlqU32();
        return input.Bytes(length);
    }

    /// <summary>
    /// The effective protection level in a GetVarSubstreamed reply: the return value, an optional
    /// zero marker, then a scalar UDInt. 0 no protection, 1 full access, 2 read access, 3 HMI
    /// access, 4 no access.
    /// </summary>
    public static long DecodeProtectionLevel(byte[] payload) {
        ByteReader input = new ByteReader(payload);
        CheckReturnValue(input, "GetVarSubstreamed for the protection level");
        ValueStart((flags, datatype) => datatype == 0x04 && (flags & 0x10) == 0, input);
        int flags = input.U8();
        int datatype = input.U8();
        if (datatype != 0x04 || (flags & 0x10) != 0) {
            throw DecodeException.Invalid("expected a scalar UDInt, got flags " + flags + " type " + datatype);
        }
        return input.VlqU32();
    }

    internal static string StrictUtf8(byte[] data) {
        try {
            return new UTF8Encoding(false, true).GetString(data);
        } catch (DecoderFallbackException) {
            return null;
        }
    }

    /// <summary>
    /// The device string of a ServerSessionVersion, such as <c>1;6ES7 512-1CK01-0AB0;V2.9</c>: the
    /// first place where element 319 is followed by a valid UTF-8 WString, or null.
    /// </summary>
    public static string SessionVersionString(byte[] raw) {
        for (int index = 0; index + 2 <= raw.Length; index++) {
            if ((raw[index] & 0xff) != 0x82 || (raw[index + 1] & 0xff) != 0x3f) {
                continue;
            }
            try {
                ByteReader input = new ByteReader(raw, index + 2, raw.Length);
                input.U8();
                if (input.U8() != DataType.WSTRING) {
                    continue;
                }
                long length = input.VlqU32();
                string text = StrictUtf8(input.Bytes(length));
                if (text != null) {
                    return text;
                }
            } catch (DecodeException) {
                // not here
            }
        }
        return null;
    }

    /// <summary>
    /// (SystemOMS, ProjectOMS) of a ServerSessionVersion struct: elements 315 and 316, read by
    /// walking the struct at its element boundaries. Null when it has no readable SystemOMS (a
    /// bare UDInt ServerSessionVersion); the second entry is null when element 316 is absent,
    /// which is not the same as an explicit 0 (no project loaded).
    /// </summary>
    public static long[] SessionOmsVersion(byte[] raw) {
        Dictionary<long, long> elements = new();
        if (raw == null || raw.Length < 2 || (raw[1] & 0xff) != DataType.STRUCT) {
            return null;
        }
        int offset = 6; // flags, datatype, 4-byte struct id
        try {
            while (offset < raw.Length) {
                Vlq.Decoded key = Vlq.DecodeUInt32(raw, offset);
                offset += key.Consumed;
                if (key.Value == 0 || offset + 2 > raw.Length) {
                    break;
                }
                int flags = raw[offset] & 0xff;
                int datatype = raw[offset + 1] & 0xff;
                int valueStart = offset + 2;
                if ((flags & 0x10) != 0) {
                    break;
                }
                Vlq.Decoded first = Vlq.DecodeUInt32(raw, valueStart);
                if (datatype == DataType.UDINT) {
                    elements.Put(key.Value, first.Value);
                    offset = valueStart + first.Consumed;
                } else if (datatype == DataType.WSTRING || datatype == DataType.BLOB || datatype == DataType.S7STRING) {
                    long end = valueStart + first.Consumed + first.Value;
                    if (end > raw.Length) {
                        break;
                    }
                    offset = (int) end;
                } else {
                    break;
                }
            }
        } catch (Exception e) when (e is not S7CommPlusException) {
            // keep what decoded before the damage
        }
        long? system = elements.Get(315L);
        if (system == null) {
            return null;
        }
        long? project = elements.Get(316L);
        return project == null ? new long[] {system.Value} : new long[] {system.Value, project.Value};
    }

    private static bool IsAsciiSpace(int c) {
        return c == ' ' || c == '\t' || c == '\n' || c == '\r' || c == 0x0b || c == 0x0c || (c >= 0x1c && c <= 0x1f);
    }

    private static bool IsAsciiDigit(int c) {
        return c >= '0' && c <= '9';
    }

    /// <summary>The series digit of the last model number in an order number, or -1.</summary>
    internal static int ModelSeries(int[] field) {
        int found = -1;
        for (int i = 0; i < field.Length; i++) {
            if (field[i] != '1' && field[i] != '7') {
                continue;
            }
            int j = i + 1;
            while (j < field.Length && IsAsciiSpace(field[j])) {
                j++;
            }
            if (j + 2 < field.Length && IsAsciiDigit(field[j]) && IsAsciiDigit(field[j + 1]) && IsAsciiDigit(field[j + 2])) {
                found = field[j];
            }
        }
        return found;
    }

    /// <summary>The index past the upper-case ASCII prefix at <c>at</c>, matched in any case, or -1.</summary>
    private static int SkipPrefix(int[] field, int at, string prefix) {
        if (at + prefix.Length > field.Length) {
            return -1;
        }
        for (int i = 0; i < prefix.Length; i++) {
            int c = field[at + i];
            if (c >= 'a' && c <= 'z') {
                c -= 32;
            }
            if (c != prefix[i]) {
                return -1;
            }
        }
        return at + prefix.Length;
    }

    private static int SkipSpaces(int[] field, int at) {
        while (at < field.Length && IsAsciiSpace(field[at])) {
            at++;
        }
        return at;
    }

    /// <summary>
    /// The series digit of an order number as s7commplus <c>_parse_paom_string</c> picks it: 5 for a SINUMERIK ONE
    /// (6FC5 5xx, 6FC5 317), the 2 or 5 after 6AG2 for a SIPLUS RAIL number, else <c>ModelSeries</c>; or -1.
    /// </summary>
    internal static int OrderNumberSeries(int[] field) {
        int at = SkipPrefix(field, 0, "6FC5");
        if (at >= 0) {
            at = SkipSpaces(field, at);
            if (at + 2 < field.Length
                    && ((field[at] == '5' && IsAsciiDigit(field[at + 1]) && IsAsciiDigit(field[at + 2]))
                            || (field[at] == '3' && field[at + 1] == '1' && field[at + 2] == '7'))) {
                return '5';
            }
        }
        at = SkipPrefix(field, SkipSpaces(field, 0), "6AG2");
        if (at >= 0) {
            at = SkipSpaces(field, at);
            if (at + 2 < field.Length && (field[at] == '2' || field[at] == '5') && IsAsciiDigit(field[at + 1])
                    && IsAsciiDigit(field[at + 2])) {
                return field[at];
            }
        }
        return ModelSeries(field);
    }

    private static bool IsAsciiLetter(int c) {
        return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
    }

    /// <summary>
    /// Whether an order number is an S7-1200 G2's, as s7commplus <c>_S7_1200_G2_ORDER_NUMBER</c> matches it: an
    /// S7-1200 number (21x) whose second group has a 5 in its fourth place (6ES7 214-1AH50-0XB0, 6ES7 216-1AL51-0XB0,
    /// 6AG1 214-1AF50-2XB0).
    /// </summary>
    internal static bool IsS71200G2(int[] field) {
        int at = SkipSpaces(field, 0);
        if (at >= field.Length || field[at] != '6') {
            return false;
        }
        int next = SkipPrefix(field, at + 1, "ES7");
        if (next < 0) {
            next = SkipPrefix(field, at + 1, "AG");
            if (next < 0 || next >= field.Length || !IsAsciiDigit(field[next])) {
                return false;
            }
            next++;
        }
        int p = SkipSpaces(field, next);
        return p + 10 <= field.Length && field[p] == '2' && field[p + 1] == '1' && IsAsciiDigit(field[p + 2])
                && field[p + 3] == '-' && IsAsciiDigit(field[p + 4]) && IsAsciiLetter(field[p + 5])
                && IsAsciiLetter(field[p + 6]) && field[p + 7] == '5' && IsAsciiDigit(field[p + 8])
                && field[p + 9] == '-';
    }

    /// <summary><c>major * 100 + minor</c> of a field that is exactly V or S, 1-2 digits, a dot and 1-4 digits; or -1.</summary>
    internal static int FirmwareNumber(int[] field) {
        if (field.Length == 0 || "VvSs".JIndexOf(field[0]) < 0) {
            return -1;
        }
        int i = 1;
        int major = 0;
        while (i < field.Length && IsAsciiDigit(field[i])) {
            major = major * 10 + (field[i] - '0');
            i++;
        }
        int majorDigits = i - 1;
        if (i >= field.Length || field[i] != '.') {
            return -1;
        }
        i++;
        int minorDigits = field.Length - i;
        int minor = 0;
        for (; i < field.Length; i++) {
            if (!IsAsciiDigit(field[i])) {
                return -1;
            }
            minor = minor * 10 + (field[i] - '0');
        }
        if (majorDigits < 1 || majorDigits > 2 || minorDigits < 1 || minorDigits > 4) {
            return -1;
        }
        return major * 100 + minor;
    }

    /// <summary>The exchange the firmware of a device string expects, or null when it does not support legitimation.</summary>
    public static Mode? DecideMode(string? text) {
        if (text == null || text.JIndexOf('\n') >= 0) {
            return null;
        }
        string[] fields = text.JSplit(";", -1);
        if (fields.Length < 3) {
            return null;
        }
        int[] model = fields[1].CodePoints();
        int series = OrderNumberSeries(model);
        int firmware = FirmwareNumber(fields[fields.Length - 1].CodePoints());
        if (series < 0 || firmware < 0) {
            return null;
        }
        if (series == '5') {
            return firmware < 209 ? null : firmware < 301 ? Mode.LEGACY : Mode.NEW;
        } else if (series == '2' && IsS71200G2(model)) {
            return Mode.NEW;
        } else if (series == '2') {
            return firmware < 403 ? null : firmware < 407 ? Mode.LEGACY : Mode.NEW;
        } else if (series == '6') {
            return firmware < 2109 ? null : Mode.LEGACY;
        }
        return null;
    }

    /// <summary>The legacy response: SHA-1(password) XORed with the 20-byte challenge.</summary>
    public static byte[] LegacyResponse(string password, byte[] challenge) {
        byte[] hash = Crypto.Sha1(password.JGetBytes(Encoding.UTF8));
        byte[] response = new byte[20];
        for (int i = 0; i < 20; i++) {
            response[i] = (byte) (hash[i] ^ challenge[i]);
        }
        return response;
    }

    private static byte[] BlobValue(byte[] data) {
        return new ByteWriter().U8(0).U8(DataType.BLOB).VlqU32(0).VlqU32(data.Length).Bytes(data).ToByteArray();
    }

    /// <summary>
    /// The plaintext of the new exchange: a struct with the legitimation type, the user name and
    /// the password, each a BLOB. Without a user name the type is 1 and the password travels as its
    /// SHA-1 hash; with one the type is 2 and it travels as UTF-8.
    /// </summary>
    internal static byte[] NewPayload(string password, string username) {
        bool user = username.Length != 0;
        byte[] secret = user ? password.JGetBytes(Encoding.UTF8) : Crypto.Sha1(password.JGetBytes(Encoding.UTF8));
        return new ByteWriter().U8(0).U8(DataType.STRUCT).U32(40400)
                .VlqU32(40401).U8(0).U8(DataType.UDINT).VlqU32(user ? 2 : 1)
                .VlqU32(40402).Bytes(BlobValue(username.JGetBytes(Encoding.UTF8)))
                .VlqU32(40403).Bytes(BlobValue(secret)).U8(0).ToByteArray();
    }

    /// <summary>
    /// The new response: the payload under AES-256-CBC with key SHA-256(OMS secret) and the first 16
    /// challenge bytes as the IV.
    /// </summary>
    public static byte[] NewResponse(string password, string username, byte[] challenge, byte[] omsSecret) {
        return Crypto.AesCbcEncrypt(Crypto.Sha256(omsSecret), J.CopyOf(challenge, 16),
                NewPayload(password, username));
    }

    /// <summary>The SetVariable value of a response: a USINT array (legacy, address 304) or a BLOB (new, address 1846).</summary>
    internal static byte[] ResponseValue(Mode mode, byte[] response) {
        if (mode == Mode.LEGACY) {
            return new ByteWriter().U8(0x10).U8(DataType.USINT).VlqU32(response.Length).Bytes(response).ToByteArray();
        }
        return new ByteWriter().U8(0).U8(DataType.BLOB).U8(0).VlqU32(response.Length).Bytes(response).ToByteArray();
    }

    /// <summary>Whether a return value names refused credentials.</summary>
    internal static bool CredentialsRefused(long value) {
        ReturnValue decoded = ReturnValue.Of(value);
        return decoded.Code == ReturnValue.SERVICE_SESSION_DELEGITIMATED
                || decoded.Code == ReturnValue.SERVICE_SESSION_DELEGITIMATED_LEGACY
                || (decoded.Source == 24 && decoded.Generic == 3);
    }
}
