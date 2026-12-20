using System.Collections;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace S7CommPlus;

/// <summary>
/// .NET values for PLC tags, a port of s7commplus <c>values</c>: per-type conversion of a tag's
/// raw bytes (what <c>Client.ReadTags</c> returns and <c>Client.WriteTags</c> sends) and the
/// assembly of structs and arrays from the browsed leaves.
/// </summary>
/// <remarks>
/// <para>
/// The layouts follow s7commplus, which read and wrote them on PLCSIM Advanced and an
/// S7-1500 (CPU 1511 and 1512C-1 PN, FW V2.9); no S7-1200 has been checked. The value ranges are
/// the TIA Portal ones s7commplus uses, not verified on hardware: DATE 1990-01-01 to 2168-12-31,
/// DATE_AND_TIME 1990 to 2089, LDT and DTL 1970-01-01 to 2262-04-11 23:47:16.854775807, STRING up
/// to 254 and WSTRING up to 16382 characters.
/// </para>
/// <para>
/// .NET types: BOOL is a <see cref="bool"/>; the integers, bit strings and system types (HW_*,
/// OB_*, EVENT_*, CONN_*, DB_*, PORT, RTM, PIP, AOM_IDENT, the OPC UA types) a <see cref="long"/>, except
/// LWORD and ULINT, which are a <see cref="ulong"/>; REAL a <see cref="float"/> and LREAL a <see cref="double"/>;
/// CHAR, WCHAR, STRING and WSTRING a <see cref="string"/>; DATE a <see cref="DateOnly"/>; TIME, LTIME and S5TIME
/// a <see cref="TimeSpan"/>; TIME_OF_DAY and LTOD a <see cref="TimeOnly"/>; DATE_AND_TIME, LDT and DTL a
/// <see cref="DateTime"/> of kind <see cref="DateTimeKind.Unspecified"/>. The .NET time types count in 100 ns
/// ticks, so the nanoseconds of LTIME, LTOD, LDT and DTL are rounded down to whole ticks (Python keeps
/// microseconds). No PLC date or time type stores a time zone: a <see cref="DateTimeOffset"/> is refused.
/// </para>
/// </remarks>
public static class Values
{
    private static readonly DateOnly Epoch1990 = new(1990, 1, 1);
    private static readonly DateTime Epoch1970 = new(1970, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
    private const long MsPerDay = 86_400_000L;
    private const long NsPerDay = 86_400_000_000_000L;
    private static readonly long DateMaxDays = new DateOnly(2168, 12, 31).DayNumber - Epoch1990.DayNumber;
    private const string LdtRange = "1970-01-01 to 2262-04-11 23:47:16.854775807";
    private static readonly DateTime LdtMax = Epoch1970.AddTicks(long.MaxValue / 100);
    private const int StringMax = 254;
    private const int WStringMax = 16382;
    private static readonly long[] S5BasesMs = { 10, 100, 1000, 10000 };

    /// <summary>The members of a DTL, which the catalog lists as leaves of the DTL tag.</summary>
    internal static readonly IReadOnlyList<string> DTL_MEMBERS =
        new[] { "YEAR", "MONTH", "DAY", "WEEKDAY", "HOUR", "MINUTE", "SECOND", "NANOSECOND" };

    private const int REAL = 8;
    private const int LREAL = 48;
    private const int WCHAR = 61;
    private const int DATE = 9;
    private const int TIMEOFDAY = 10;
    private const int TIME = 11;
    private const int S5TIME = 12;
    private const int DATEANDTIME = 14;
    private const int LTIME = 64;
    private const int LTOD = 65;
    private const int LDT = 66;

    /// <summary>An integer format: its size in bytes and whether it is signed.</summary>
    private readonly record struct IntFormat(int Size, bool Signed);

    private static readonly Dictionary<int, IntFormat> Formats = BuildFormats();

    private static Dictionary<int, IntFormat> BuildFormats()
    {
        var formats = new Dictionary<int, IntFormat>();
        void Add(int id, int size, bool signed) => formats[id] = new IntFormat(size, signed);
        // s7commplus values._FORMATS, without REAL and LREAL.
        Add(2, 1, false); // BYTE
        Add(4, 2, false); // WORD
        Add(6, 4, false); // DWORD
        Add(51, 8, false); // LWORD
        Add(55, 1, true); // SINT
        Add(5, 2, true); // INT
        Add(7, 4, true); // DINT
        Add(50, 8, true); // LINT
        Add(52, 1, false); // USINT
        Add(53, 2, false); // UINT
        Add(54, 4, false); // UDINT
        Add(49, 8, false); // ULINT
        Add(128, 4, false); // AOMIDENT
        Add(129, 4, false); // EVENT_ANY
        Add(130, 4, false); // EVENT_ATT
        Add(134, 4, false); // EVENT_HWINT
        for (int id = 144; id <= 156; id++)
        {
            Add(id, 2, false); // HW_ANY .. HW_IEPORT
        }
        for (int id = 160; id <= 164; id++)
        {
            Add(id, 2, true); // OB_ANY, OB_DELAY, OB_TOD, OB_CYCLIC, OB_ATT
        }
        Add(168, 2, false); // CONN_ANY
        Add(169, 2, false); // CONN_PRG
        Add(170, 2, false); // CONN_OUC
        Add(171, 4, false); // CONN_R_ID
        Add(173, 2, false); // PORT
        Add(174, 2, false); // RTM
        Add(175, 2, false); // PIP
        Add(192, 2, true); // OB_PCYCLE
        Add(193, 2, true); // OB_HWINT
        Add(195, 2, true); // OB_DIAG
        Add(196, 2, true); // OB_TIMEERROR
        Add(197, 2, true); // OB_STARTUP
        Add(200, 1, false); // OPC_UA_LOCALIZEDTEXTENCODINGMASK
        Add(201, 4, false); // OPC_UA_BYTESTRINGACTUALLENGTH
        Add(208, 2, false); // DB_ANY
        Add(209, 2, false); // DB_WWW
        Add(210, 2, false); // DB_DYN
        return formats;
    }

    /// <summary>The raw bytes do not hold a valid value of the type; keep them as bytes.</summary>
    private sealed class Undecodable : Exception
    {
    }

    // --- Decoding ------------------------------------------------------------------------------

    /// <summary>
    /// The .NET value of <paramref name="raw"/> for a tag of <paramref name="softdatatype"/> (see the class
    /// documentation), or a copy of <paramref name="raw"/> itself when the bytes have the wrong length or lie
    /// outside the type's range, or the type has no conversion.
    /// </summary>
    public static object Decode(int softdatatype, byte[] raw)
    {
        try
        {
            return DecodeOrThrow(softdatatype, raw);
        }
        catch (Undecodable)
        {
            return raw.ToArray();
        }
    }

    private static ulong Unsigned(byte[] raw, int offset, int size)
    {
        ulong value = 0;
        for (int i = 0; i < size; i++)
        {
            value = value << 8 | raw[offset + i];
        }
        return value;
    }

    private static void Length(byte[] raw, int size)
    {
        if (raw.Length != size)
        {
            throw new Undecodable();
        }
    }

    private static int Bcd(int b)
    {
        int high = (b >> 4) & 0x0f;
        int low = b & 0x0f;
        if (high > 9 || low > 9)
        {
            throw new Undecodable();
        }
        return high * 10 + low;
    }

    private static readonly Encoding StrictUtf16 = new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true);

    private static string Utf16(byte[] raw, int offset, int length)
    {
        try
        {
            return StrictUtf16.GetString(raw, offset, length);
        }
        catch (ArgumentException)
        {
            throw new Undecodable();
        }
    }

    private static object DecodeOrThrow(int sdt, byte[] raw)
    {
        if (sdt == Softdatatype.BOOL || sdt == Softdatatype.BBOOL)
        {
            Length(raw, 1);
            return raw[0] != 0;
        }
        if (Formats.TryGetValue(sdt, out IntFormat format))
        {
            Length(raw, format.Size);
            ulong value = Unsigned(raw, 0, format.Size);
            if (format.Size == 8 && !format.Signed)
            {
                return value;
            }
            if (format.Signed)
            {
                int shift = 64 - 8 * format.Size;
                return (long)value << shift >> shift;
            }
            return (long)value;
        }
        switch (sdt)
        {
            case REAL:
                Length(raw, 4);
                return BitConverter.Int32BitsToSingle((int)Unsigned(raw, 0, 4));
            case LREAL:
                Length(raw, 8);
                return BitConverter.Int64BitsToDouble((long)Unsigned(raw, 0, 8));
            case Softdatatype.CHAR:
                Length(raw, 1);
                return ((char)raw[0]).ToString();
            case WCHAR:
                Length(raw, 2);
                return Utf16(raw, 0, 2);
            case Softdatatype.STRING:
            {
                // [max length][current length][characters, padded to max length]
                if (raw.Length < 2)
                {
                    throw new Undecodable();
                }
                int maximum = raw[0];
                int current = raw[1];
                if (maximum > StringMax || current > maximum || 2 + current > raw.Length)
                {
                    throw new Undecodable();
                }
                return Encoding.Latin1.GetString(raw, 2, current);
            }
            case Softdatatype.WSTRING:
            {
                if (raw.Length < 4)
                {
                    throw new Undecodable();
                }
                long maximum = (long)Unsigned(raw, 0, 2);
                long current = (long)Unsigned(raw, 2, 2);
                if (maximum > WStringMax || current > maximum || 4 + 2 * current > raw.Length)
                {
                    throw new Undecodable();
                }
                return Utf16(raw, 4, (int)(2 * current));
            }
            case DATE:
            {
                Length(raw, 2);
                long days = (long)Unsigned(raw, 0, 2);
                if (days > DateMaxDays)
                {
                    throw new Undecodable();
                }
                return Epoch1990.AddDays((int)days);
            }
            case TIME:
                Length(raw, 4);
                return TimeSpan.FromMilliseconds((int)Unsigned(raw, 0, 4));
            case LTIME:
                Length(raw, 8);
                return TimeSpan.FromTicks((long)Unsigned(raw, 0, 8) / 100);
            case TIMEOFDAY:
            {
                Length(raw, 4);
                long ms = (long)Unsigned(raw, 0, 4);
                if (ms >= MsPerDay)
                {
                    throw new Undecodable();
                }
                return new TimeOnly(ms * TimeSpan.TicksPerMillisecond);
            }
            case LTOD:
            {
                Length(raw, 8);
                long ns = (long)Unsigned(raw, 0, 8);
                if (ns < 0 || ns >= NsPerDay)
                {
                    throw new Undecodable();
                }
                return new TimeOnly(ns / 100);
            }
            case LDT:
            {
                Length(raw, 8);
                long ns = (long)Unsigned(raw, 0, 8);
                if (ns < 0)
                {
                    throw new Undecodable();
                }
                return Epoch1970.AddTicks(ns / 100);
            }
            case DATEANDTIME:
            {
                // BCD: year, month, day, hour, minute, second, two and a half bytes of
                // milliseconds, then the weekday nibble (1 = Sunday).
                Length(raw, 8);
                int[] fields = new int[6];
                for (int i = 0; i < 6; i++)
                {
                    fields[i] = Bcd(raw[i]);
                }
                int lastDigit = raw[7] >> 4;
                if (lastDigit > 9)
                {
                    throw new Undecodable();
                }
                int millis = Bcd(raw[6]) * 10 + lastDigit;
                int year = fields[0] + (fields[0] >= 90 ? 1900 : 2000);
                try
                {
                    return new DateTime(year, fields[1], fields[2], fields[3], fields[4], fields[5], millis, DateTimeKind.Unspecified);
                }
                catch (ArgumentOutOfRangeException)
                {
                    throw new Undecodable();
                }
            }
            case S5TIME:
            {
                Length(raw, 2);
                int word = (int)Unsigned(raw, 0, 2);
                long baseMs = S5BasesMs[(word >> 12) & 0x3];
                long value = Bcd((word >> 8) & 0x0f) * 100L + Bcd(word & 0xff);
                return TimeSpan.FromMilliseconds(value * baseMs);
            }
            default:
                throw new Undecodable();
        }
    }

    // --- Encoding ------------------------------------------------------------------------------

    /// <summary>
    /// The raw bytes of <paramref name="value"/> for a tag of <paramref name="softdatatype"/>, in the layout
    /// <see cref="Decode"/> takes. Accepts the types <see cref="Decode"/> returns. BOOL also takes 0 or 1 and
    /// the integer types any integral number (<see cref="sbyte"/> to <see cref="ulong"/>, <see cref="BigInteger"/>)
    /// in range; REAL and LREAL any number, including the infinities and NaN; CHAR and WCHAR also a
    /// <see cref="char"/>. Time types also take an integral number in their own unit (milliseconds for TIME,
    /// TIME_OF_DAY and S5TIME, nanoseconds for LTIME, LTOD and LDT). <paramref name="stringLength"/> is the
    /// declared length of a STRING (1 to 254) or WSTRING (1 to 16382), as the tag catalog gives it; the header
    /// and the zero padding are built from it, so it is required for these two types.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// <paramref name="value"/> has the wrong type, is out of range for the PLC type or carries a time zone, a
    /// STRING or WSTRING length is unknown (0) or out of range, or the type cannot be written.
    /// </exception>
    public static byte[] Encode(int softdatatype, object? value, int stringLength)
    {
        string name = Softdatatype.Name(softdatatype);
        if (softdatatype == Softdatatype.BOOL || softdatatype == Softdatatype.BBOOL)
        {
            if (value is bool b)
            {
                return new[] { (byte)(b ? 1 : 0) };
            }
            if (!IsIntegral(value))
            {
                throw new ArgumentException(name + " takes a bool, got " + TypeName(value));
            }
            BigInteger number = Integral(value!);
            if (!number.IsZero && !number.IsOne)
            {
                throw new ArgumentException(name + " takes a bool, 0 or 1, got " + value);
            }
            return new[] { (byte)number };
        }
        if (Formats.TryGetValue(softdatatype, out IntFormat format))
        {
            if (!IsIntegral(value))
            {
                throw new ArgumentException(name + " takes an integer, got " + TypeName(value));
            }
            return Pack(Integral(value!), format.Size, format.Signed, name);
        }
        switch (softdatatype)
        {
            case REAL:
            case LREAL:
            {
                double d;
                bool floating = value is double or float;
                switch (value)
                {
                    case double dv:
                        d = dv;
                        break;
                    case float fv:
                        d = fv;
                        break;
                    case decimal m:
                        d = (double)m;
                        break;
                    default:
                        if (!IsIntegral(value))
                        {
                            throw new ArgumentException(name + " takes a floating-point number, got " + TypeName(value));
                        }
                        d = (double)Integral(value!);
                        break;
                }
                if (double.IsInfinity(d) && !floating)
                {
                    throw new ArgumentException(value + " does not fit a " + name);
                }
                if (softdatatype == LREAL)
                {
                    return Bytes(BitConverter.DoubleToInt64Bits(d), 8);
                }
                float f = (float)d;
                if (float.IsInfinity(f) && !double.IsInfinity(d))
                {
                    throw new ArgumentException(value + " does not fit a REAL");
                }
                return Bytes(BitConverter.SingleToInt32Bits(f) & 0xffffffffL, 4);
            }
            case Softdatatype.CHAR:
            case WCHAR:
            {
                string? text = value is char c ? c.ToString() : value as string;
                if (text == null || CodePoints(text) != 1)
                {
                    throw new ArgumentException(name + " takes a one-character string, got " + Describe(value));
                }
                byte[] raw = softdatatype == Softdatatype.CHAR ? Latin1(text, name) : Utf16Bytes(text, name);
                if (raw.Length != (softdatatype == Softdatatype.CHAR ? 1 : 2))
                {
                    throw new ArgumentException(Describe(value) + " cannot be stored in a " + name);
                }
                return raw;
            }
            case Softdatatype.STRING:
            case Softdatatype.WSTRING:
            {
                if (value is not string text)
                {
                    throw new ArgumentException(name + " takes a string, got " + TypeName(value));
                }
                bool wide = softdatatype == Softdatatype.WSTRING;
                int limit = wide ? WStringMax : StringMax;
                if (stringLength == 0)
                {
                    // A guessed maximum would not match a shorter declaration: PLCSIM Advanced V8
                    // (CPU 1511) refused a STRING[10] written with a maximum length of 254.
                    throw new ArgumentException(
                        "A " + name + " is written with its declared length, which is unknown (string length 0)");
                }
                if (stringLength < 1 || stringLength > limit)
                {
                    throw new ArgumentException("A " + name + " is declared with 1 to " + limit + " characters, got " + stringLength);
                }
                byte[] chars = wide ? Utf16Bytes(text, name) : Latin1(text, name);
                int length = wide ? chars.Length / 2 : chars.Length;
                if (length > stringLength)
                {
                    throw new ArgumentException(
                        name + "[" + stringLength + "] holds at most " + stringLength + " characters, got " + length);
                }
                // Padded to the declared length: an element of an Array of String is rejected
                // otherwise (PLCSIM Advanced, CPU 1511, FW V2.9).
                int header = wide ? 4 : 2;
                int unit = wide ? 2 : 1;
                byte[] output = new byte[header + stringLength * unit];
                if (wide)
                {
                    output[0] = (byte)(stringLength >> 8);
                    output[1] = (byte)stringLength;
                    output[2] = (byte)(length >> 8);
                    output[3] = (byte)length;
                }
                else
                {
                    output[0] = (byte)stringLength;
                    output[1] = (byte)length;
                }
                Array.Copy(chars, 0, output, header, chars.Length);
                return output;
            }
            case DATE:
            {
                if (value is not DateOnly date)
                {
                    throw new ArgumentException("DATE takes a DateOnly, got " + TypeName(value));
                }
                long days = date.DayNumber - Epoch1990.DayNumber;
                if (days < 0 || days > DateMaxDays)
                {
                    throw new ArgumentException("DATE holds 1990-01-01 to 2168-12-31, got " + date.ToString("yyyy-MM-dd"));
                }
                return Bytes(days, 2);
            }
            case TIME:
            case LTIME:
            case S5TIME:
            {
                long amount;
                if (value is TimeSpan duration)
                {
                    amount = softdatatype == LTIME ? Nanos(duration, name) : WholeMillis(duration, name);
                }
                else if (IsIntegral(value))
                {
                    amount = ToLong(value!, name);
                }
                else
                {
                    throw new ArgumentException(name + " takes a TimeSpan or an integer, got " + TypeName(value));
                }
                if (softdatatype == TIME)
                {
                    return Pack(amount, 4, true, name);
                }
                if (softdatatype == LTIME)
                {
                    return Bytes(amount, 8);
                }
                for (int index = 0; index < S5BasesMs.Length; index++)
                {
                    long baseMs = S5BasesMs[index];
                    if (amount >= 0 && amount % baseMs == 0 && amount / baseMs <= 999)
                    {
                        long count = amount / baseMs;
                        return Bytes((long)index << 12 | (count / 100) << 8 | ToBcd(count % 100), 2);
                    }
                }
                throw new ArgumentException("S5TIME cannot hold " + amount + " ms (0 to 9990 s, in steps of its time base)");
            }
            case TIMEOFDAY:
            case LTOD:
            {
                bool nanos = softdatatype == LTOD;
                long amount;
                if (value is TimeOnly time)
                {
                    long ns = time.Ticks * 100;
                    if (!nanos && ns % 1_000_000L != 0)
                    {
                        throw new ArgumentException("TIME_OF_DAY holds whole milliseconds, got " + time.ToString("HH:mm:ss.fffffff"));
                    }
                    amount = nanos ? ns : ns / 1_000_000L;
                }
                else if (IsIntegral(value))
                {
                    amount = ToLong(value!, name);
                }
                else
                {
                    RejectZoned(value, name);
                    throw new ArgumentException(name + " takes a TimeOnly or an integer, got " + TypeName(value));
                }
                if (amount < 0 || amount >= (nanos ? NsPerDay : MsPerDay))
                {
                    throw new ArgumentException(name + " must be within one day, got " + amount);
                }
                return Bytes(amount, nanos ? 8 : 4);
            }
            case LDT:
            {
                long amount;
                if (value is DateTime dateTime)
                {
                    if (dateTime < Epoch1970 || dateTime > LdtMax)
                    {
                        throw new ArgumentException("LDT holds " + LdtRange + ", got " + dateTime.ToString("O"));
                    }
                    amount = (dateTime.Ticks - Epoch1970.Ticks) * 100;
                }
                else if (IsIntegral(value))
                {
                    amount = ToLong(value!, name);
                }
                else
                {
                    RejectZoned(value, name);
                    throw new ArgumentException("LDT takes a DateTime or an integer, got " + TypeName(value));
                }
                if (amount < 0)
                {
                    throw new ArgumentException("LDT holds " + LdtRange + ", got " + value);
                }
                return Bytes(amount, 8);
            }
            case DATEANDTIME:
            {
                if (value is not DateTime dateTime)
                {
                    RejectZoned(value, "DATE_AND_TIME");
                    throw new ArgumentException("DATE_AND_TIME takes a DateTime, got " + TypeName(value));
                }
                if (dateTime.Year < 1990 || dateTime.Year > 2089)
                {
                    throw new ArgumentException("DATE_AND_TIME holds 1990 to 2089, got " + dateTime.Year);
                }
                if (dateTime.Ticks % TimeSpan.TicksPerMillisecond != 0)
                {
                    throw new ArgumentException("DATE_AND_TIME holds whole milliseconds, got " + dateTime.ToString("O"));
                }
                int millis = dateTime.Millisecond;
                int weekday = (int)dateTime.DayOfWeek + 1; // 1 = Sunday
                int[] fields =
                {
                    dateTime.Year % 100, dateTime.Month, dateTime.Day, dateTime.Hour, dateTime.Minute, dateTime.Second,
                    millis / 10,
                };
                byte[] output = new byte[8];
                for (int i = 0; i < fields.Length; i++)
                {
                    output[i] = (byte)ToBcd(fields[i]);
                }
                output[7] = (byte)((millis % 10) << 4 | weekday);
                return output;
            }
            default:
                throw new ArgumentException("Writing " + name + " values is not supported");
        }
    }

    private static bool IsIntegral(object? value) =>
        value is sbyte or byte or short or ushort or int or uint or long or ulong or BigInteger;

    private static BigInteger Integral(object value) => value switch
    {
        BigInteger big => big,
        ulong u => u,
        _ => Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture),
    };

    private static long ToLong(object value, string name)
    {
        BigInteger big = Integral(value);
        if (big < long.MinValue || big > long.MaxValue)
        {
            throw new ArgumentException(value + " does not fit a " + name);
        }
        return (long)big;
    }

    private static byte[] Pack(BigInteger value, int size, bool signed, string name)
    {
        BigInteger min = signed ? -(BigInteger.One << (8 * size - 1)) : BigInteger.Zero;
        BigInteger max = signed ? (BigInteger.One << (8 * size - 1)) - 1 : (BigInteger.One << (8 * size)) - 1;
        if (value < min || value > max)
        {
            throw new ArgumentException(value + " does not fit a " + name);
        }
        return Bytes((long)(ulong)(value & ulong.MaxValue), size);
    }

    private static byte[] Bytes(long value, int size)
    {
        byte[] output = new byte[size];
        for (int i = size - 1; i >= 0; i--)
        {
            output[i] = (byte)value;
            value >>>= 8;
        }
        return output;
    }

    private static long ToBcd(long value) => (value / 10) << 4 | value % 10;

    private static long WholeMillis(TimeSpan duration, string name)
    {
        if (duration.Ticks % TimeSpan.TicksPerMillisecond != 0)
        {
            throw new ArgumentException(name + " holds whole milliseconds, got " + duration);
        }
        return duration.Ticks / TimeSpan.TicksPerMillisecond;
    }

    private static long Nanos(TimeSpan duration, string name)
    {
        try
        {
            return checked(duration.Ticks * 100);
        }
        catch (OverflowException e)
        {
            throw new ArgumentException(duration + " does not fit a " + name, e);
        }
    }

    private static void RejectZoned(object? value, string name)
    {
        if (value is DateTimeOffset)
        {
            throw new ArgumentException(name + " stores no time zone; convert " + value + " to a local value first");
        }
    }

    private static int CodePoints(string text)
    {
        int count = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }
            count++;
        }
        return count;
    }

    private static byte[] Latin1(string text, string name)
    {
        foreach (char c in text)
        {
            if (c > 0xff)
            {
                throw new ArgumentException(Describe(text) + " cannot be stored in a " + name);
            }
        }
        return Encoding.Latin1.GetBytes(text);
    }

    private static readonly Encoding StrictUtf16Encoder =
        new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true);

    private static byte[] Utf16Bytes(string text, string name)
    {
        try
        {
            return StrictUtf16Encoder.GetBytes(text);
        }
        catch (ArgumentException e)
        {
            throw new ArgumentException(Describe(text) + " cannot be stored in a " + name, e);
        }
    }

    private static string TypeName(object? value) => value == null ? "null" : value.GetType().Name;

    private static string Describe(object? value) => value is string s ? "\"" + s + "\"" : J.ValueOf(value);

    // --- Structs and arrays from catalog leaves ------------------------------------------------

    /// <summary>An array index, one entry per dimension, compared by value.</summary>
    internal sealed class Index : IEquatable<Index>
    {
        public Index(IEnumerable<int> values) => Values = values.ToArray();

        public int[] Values { get; }

        public bool Equals(Index? other) => other != null && Values.AsSpan().SequenceEqual(other.Values);

        public override bool Equals(object? obj) => Equals(obj as Index);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            foreach (int v in Values)
            {
                hash.Add(v);
            }
            return hash.ToHashCode();
        }

        public override string ToString() => "[" + string.Join(",", Values) + "]";
    }

    /// <summary>A member path compared by value: member names and <see cref="Index"/> steps.</summary>
    private sealed class PathKey : IEquatable<PathKey>
    {
        public PathKey(IEnumerable<object> steps) => Steps = steps.ToArray();

        public object[] Steps { get; }

        public bool Equals(PathKey? other) => other != null && Steps.SequenceEqual(other.Steps);

        public override bool Equals(object? obj) => Equals(obj as PathKey);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            foreach (object v in Steps)
            {
                hash.Add(v);
            }
            return hash.ToHashCode();
        }
    }

    private static readonly Regex Token = new(@"\G(?:\.([^.\[\]]+)|\[(-?\d+(?:,-?\d+)*)\])");

    /// <summary>
    /// The part of <paramref name="name"/> after <paramref name="prefix"/>, split into member names
    /// (<see cref="string"/>) and array indices (<see cref="Index"/>, one value per dimension):
    /// <c>"DB.s.arr[1].x"</c> below <c>"DB.s"</c> is <c>["arr", [1], "x"]</c>.
    /// </summary>
    internal static List<object> MemberPath(string prefix, string name)
    {
        string rest = name[prefix.Length..];
        var path = new List<object>();
        int position = 0;
        while (position < rest.Length)
        {
            Match match = Token.Match(rest, position);
            if (!match.Success)
            {
                throw new ArgumentException("Cannot split " + name + " below " + prefix);
            }
            if (match.Groups[1].Success)
            {
                path.Add(match.Groups[1].Value);
            }
            else
            {
                path.Add(new Index(match.Groups[2].Value.Split(',').Select(index => J.ParseInt(index))));
            }
            position = match.Index + match.Length;
        }
        return path;
    }

    /// <summary>Whether the catalog name <paramref name="name"/> lies inside the struct or array <paramref name="prefix"/>.</summary>
    public static bool IsMember(string prefix, string name) =>
        name.Length > prefix.Length && name.StartsWith(prefix, StringComparison.Ordinal)
        && (name[prefix.Length] == '.' || name[prefix.Length] == '[');

    /// <summary>
    /// The struct (a <c>Dictionary&lt;string, object&gt;</c> in member order) or array (a
    /// <c>List&lt;object&gt;</c> in index order, nested per dimension; element 0 is the declared lower bound) at
    /// <paramref name="prefix"/>, built from its decoded leaves. A struct whose members are exactly a DTL's
    /// becomes a <see cref="DateTime"/>; one with an invalid date stays a dictionary.
    /// </summary>
    /// <exception cref="ArgumentException">A leaf is not inside <paramref name="prefix"/> or two leaves clash.</exception>
    public static object Assemble(string prefix, IEnumerable<KeyValuePair<string, object>> leaves)
    {
        var root = new OrderedMap();
        foreach (KeyValuePair<string, object> leaf in leaves)
        {
            string name = leaf.Key;
            List<object> path = MemberPath(prefix, name);
            if (path.Count == 0)
            {
                throw new ArgumentException(name + " is not inside " + prefix);
            }
            OrderedMap node = root;
            for (int i = 0; i < path.Count - 1; i++)
            {
                object step = path[i];
                if (!node.TryGet(step, out object? child))
                {
                    child = new OrderedMap();
                    node.Add(step, child);
                }
                if (child is not OrderedMap next)
                {
                    throw new ArgumentException(name + " nests below the leaf " + step);
                }
                node = next;
            }
            object last = path[^1];
            if (node.ContainsKey(last))
            {
                throw new ArgumentException(name + " names a leaf twice or below another leaf");
            }
            node.Add(last, leaf.Value);
        }
        return Finish(root);
    }

    /// <summary>A dictionary that keeps insertion order, keyed by path steps.</summary>
    private sealed class OrderedMap
    {
        private readonly Dictionary<object, int> _index = new();
        public readonly List<KeyValuePair<object, object>> Entries = new();

        public bool ContainsKey(object key) => _index.ContainsKey(key);

        public bool TryGet(object key, out object? value)
        {
            if (_index.TryGetValue(key, out int at))
            {
                value = Entries[at].Value;
                return true;
            }
            value = null;
            return false;
        }

        public void Add(object key, object value)
        {
            _index[key] = Entries.Count;
            Entries.Add(new KeyValuePair<object, object>(key, value));
        }
    }

    private static object Finish(object node)
    {
        if (node is not OrderedMap map)
        {
            return node;
        }
        if (map.Entries.Count != 0 && map.Entries.All(entry => entry.Key is Index))
        {
            var elements = new List<KeyValuePair<int[], object>>();
            foreach (var entry in map.Entries)
            {
                elements.Add(new KeyValuePair<int[], object>(((Index)entry.Key).Values, Finish(entry.Value)));
            }
            return NestIndices(elements);
        }
        var members = new Dictionary<string, object>();
        foreach (var entry in map.Entries)
        {
            members[J.ValueOf(entry.Key)] = Finish(entry.Value);
        }
        if (members.Count == DTL_MEMBERS.Count && DTL_MEMBERS.All(members.ContainsKey))
        {
            DateTime? dateTime = Dtl(members);
            if (dateTime != null)
            {
                return dateTime.Value;
            }
        }
        return members;
    }

    private static DateTime? Dtl(Dictionary<string, object> members)
    {
        int[] fields = new int[DTL_MEMBERS.Count];
        for (int i = 0; i < fields.Length; i++)
        {
            if (members[DTL_MEMBERS[i]] is not long number || number < int.MinValue || number > int.MaxValue)
            {
                return null;
            }
            fields[i] = (int)number;
        }
        if (fields[0] < 1 || fields[0] > 9999)
        {
            return null;
        }
        try
        {
            return new DateTime(fields[0], fields[1], fields[2], fields[4], fields[5], fields[6], DateTimeKind.Unspecified)
                .AddTicks(fields[7] / 100);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static int CompareIndices(int[] a, int[] b)
    {
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            int c = a[i].CompareTo(b[i]);
            if (c != 0)
            {
                return c;
            }
        }
        return a.Length.CompareTo(b.Length);
    }

    /// <summary><c>{(i, j, ...): value}</c> as nested lists ordered by index.</summary>
    private static List<object> NestIndices(List<KeyValuePair<int[], object>> elements)
    {
        if (elements.All(entry => entry.Key.Length == 1))
        {
            var sorted = elements.ToList();
            sorted.Sort((x, y) => CompareIndices(x.Key, y.Key));
            return sorted.Select(entry => entry.Value).ToList();
        }
        var groups = new SortedDictionary<int, List<KeyValuePair<int[], object>>>();
        foreach (var entry in elements)
        {
            if (!groups.TryGetValue(entry.Key[0], out var group))
            {
                group = new List<KeyValuePair<int[], object>>();
                groups[entry.Key[0]] = group;
            }
            group.Add(new KeyValuePair<int[], object>(entry.Key[1..], entry.Value));
        }
        return groups.Values.Select(group => (object)NestIndices(group)).ToList();
    }

    private static Dictionary<object, object> DtlMembers(DateTime value)
    {
        if (value < Epoch1970 || value > LdtMax)
        {
            throw new ArgumentException("DTL holds " + LdtRange + ", got " + value.ToString("O"));
        }
        return new Dictionary<object, object>
        {
            ["YEAR"] = (long)value.Year,
            ["MONTH"] = (long)value.Month,
            ["DAY"] = (long)value.Day,
            ["WEEKDAY"] = (long)((int)value.DayOfWeek + 1), // 1 = Sunday
            ["HOUR"] = (long)value.Hour,
            ["MINUTE"] = (long)value.Minute,
            ["SECOND"] = (long)value.Second,
            ["NANOSECOND"] = (value.Ticks % TimeSpan.TicksPerSecond) * 100,
        };
    }

    /// <summary>A key a caller gave: a member name, or an index (<see cref="int"/> or a list of them).</summary>
    private static object NormalizeKey(object key) => key switch
    {
        int i => new Index(new[] { i }),
        IEnumerable<int> values => new Index(values),
        _ => key,
    };

    /// <summary>
    /// <paramref name="value"/> for the struct or array at <paramref name="prefix"/> mapped onto its leaf names:
    /// the inverse of <see cref="Assemble"/>. A dictionary keyed by member name may give only some members (the
    /// others are not written) but no unknown ones; a list must give every element of its array (nested lists for
    /// a multi-dimensional one), and a dictionary keyed by index (an <see cref="int"/> for one dimension, an
    /// <c>int[]</c> or other list of <see cref="int"/> for any) may give some. A <see cref="DateTime"/> is
    /// accepted for a DTL, and only for a DTL.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// A struct is not given as a dictionary (or a DTL as a DateTime), an array not as a list, a dictionary names
    /// an unknown member, a list has the wrong length, or a DTL's value is out of range.
    /// </exception>
    public static Dictionary<string, object> Split(string prefix, object value, IEnumerable<string> leafNames)
    {
        var paths = new List<KeyValuePair<string, List<object>>>();
        var children = new Dictionary<PathKey, List<object>>();
        foreach (string name in leafNames)
        {
            List<object> path = MemberPath(prefix, name);
            paths.Add(new KeyValuePair<string, List<object>>(name, path));
            for (int depth = 0; depth < path.Count; depth++)
            {
                var here = new PathKey(path.Take(depth));
                if (!children.TryGetValue(here, out var known))
                {
                    known = new List<object>();
                    children[here] = known;
                }
                if (!known.Contains(path[depth]))
                {
                    known.Add(path[depth]);
                }
            }
        }
        var isChecked = new HashSet<PathKey>();
        var result = new Dictionary<string, object>();
        foreach (var entry in paths)
        {
            List<object> path = entry.Value;
            object? node = value;
            bool given = true;
            for (int depth = 0; depth < path.Count; depth++)
            {
                List<object> herePath = path.Take(depth).ToList();
                var here = new PathKey(herePath);
                object step = path[depth];
                if (node is DateTime dateTime && children[here].Count == DTL_MEMBERS.Count
                    && DTL_MEMBERS.All(member => children[here].Contains(member)))
                {
                    node = DtlMembers(dateTime);
                }
                if (node is IDictionary map)
                {
                    var normalized = new Dictionary<object, object?>();
                    foreach (DictionaryEntry item in map)
                    {
                        normalized[NormalizeKey(item.Key)] = item.Value;
                    }
                    if (isChecked.Add(here))
                    {
                        CheckKeys(prefix, herePath, normalized, children[here]);
                    }
                    if (!normalized.TryGetValue(step, out node))
                    {
                        given = false; // not given: this leaf is left unwritten
                        break;
                    }
                }
                else if (step is Index index)
                {
                    if (node is not IList list || node is string)
                    {
                        throw new ArgumentException(prefix + Render(herePath) + " is an array; give a list, got " + TypeName(node));
                    }
                    node = Element(list, index.Values, children[here], prefix + Render(herePath));
                }
                else
                {
                    throw new ArgumentException(prefix + Render(herePath) + " is a struct; give a dictionary, got " + TypeName(node));
                }
            }
            if (given)
            {
                result[entry.Key] = node!;
            }
        }
        return result;
    }

    private static void CheckKeys(string prefix, List<object> here, Dictionary<object, object?> node, List<object> allowed)
    {
        foreach (object key in node.Keys)
        {
            if (!allowed.Contains(key))
            {
                throw new ArgumentException(prefix + Render(here) + " has no member or element " + key);
            }
        }
    }

    /// <summary>Element <paramref name="step"/> of an array given as a list (nested lists per dimension).</summary>
    private static object? Element(IList node, int[] step, List<object> indices, string where)
    {
        object? current = node;
        for (int dimension = 0; dimension < step.Length; dimension++)
        {
            var values = new SortedSet<int>();
            foreach (object full in indices)
            {
                if (full is Index index && index.Values.Length > dimension
                    && index.Values.AsSpan(0, dimension).SequenceEqual(step.AsSpan(0, dimension)))
                {
                    values.Add(index.Values[dimension]);
                }
            }
            if (current is not IList list || current is string)
            {
                throw new ArgumentException(where + " dimension " + (dimension + 1) + " must be a list, got " + TypeName(current));
            }
            if (list.Count != values.Count)
            {
                throw new ArgumentException(
                    where + " dimension " + (dimension + 1) + " has " + values.Count + " elements, got " + list.Count);
            }
            current = list[values.Count(v => v < step[dimension])];
        }
        return current;
    }

    private static string Render(List<object> path)
    {
        var output = new StringBuilder();
        foreach (object step in path)
        {
            if (step is Index index)
            {
                output.Append('[').Append(string.Join(",", index.Values)).Append(']');
            }
            else
            {
                output.Append('.').Append(step);
            }
        }
        return output.ToString();
    }
}
