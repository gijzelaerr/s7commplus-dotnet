using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;

/// <summary>
/// A decoded 64-bit S7CommPlus return value (s7commplus <c>protocol.ReturnValue</c>): bit 63 the
/// failure flag, bits 46..40 the generic category, bits 39..32 the source subsystem (0 = OMS), and
/// the code: the signed low 16 bits for source 0, the signed low 32 bits otherwise.
/// </summary>
internal sealed record ReturnValue(long Raw, bool Failed, int Generic, int Source, long Code) {
    public const int OK = 0;
    public const int SESSION_PRE_LEGITIMIZED = 17;
    public const int SERVICE_EXECUTED_WITH_PARTIAL_ERROR = 19;
    public const int SERVICE_SESSION_DELEGITIMATED = 22;
    public const int SERVICE_OBJECT_NOT_FOUND = -12;
    public const int SERVICE_ACCESS_DENIED = -100;
    public const int SERVICE_NOT_ALLOWED = -107;
    public const int SERVICE_TOO_MANY_SESSIONS = -113;
    public const int SERVICE_SESSION_DELEGITIMATED_LEGACY = -118;
    public const int SERVICE_TLS_ONLY = -520;
    public const int SERVICE_LEGITIMATED_FOR_LEVEL1 = 33;
    public const int SERVICE_LEGITIMATED_FOR_LEVEL2 = 25;
    public const int SERVICE_LEGITIMATED_FOR_LEVEL3 = 26;
    /// <summary>Error sources (bits 39..32).</summary>
    public const int SOURCE_OMS = 0;
    public const int SOURCE_SECU = 24;
    /// <summary>Generic categories (bits 46..40).</summary>
    public const int GENERIC_ACCESS_DENIED = 3;
    public const int GENERIC_SESSION_DELEGITIMATED = 25;

    public static ReturnValue Of(long Raw) {
        int Source = (int) ((Raw >>> 32) & 0xff);
        long Code = Source != 0 ? (int) Raw : (short) Raw;
        return new ReturnValue(Raw, Raw < 0, (int) ((Raw >>> 40) & 0x7f), Source, Code);
    }

    public override string ToString() {
        return J.Format("0x%016X (code %d, generic %d, source %d)", Raw, Code, Generic, Source);
    }
}
