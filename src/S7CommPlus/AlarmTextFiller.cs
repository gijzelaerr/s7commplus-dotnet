#nullable enable

using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace S7CommPlus;

/// <summary>
/// Fills the tokens of one alarm text (s7commplus <c>alarm._interpolate_associated_values</c>). An alarm of a
/// Program_Alarm has one typed value per number, as in <c>@1%d@</c>. A system diagnostics alarm has one block of bytes
/// instead: untyped BLOBs, of which the second holds them, and <c>@3W%d@</c> is its third word. A token may also name a
/// text list, whose text may hold tokens itself: <c>@1%t#280K@</c> uses list 280, <c>@1W%t#7W@</c> the list whose number
/// is in word 7 and <c>@1%t#Name@</c> a named one.
/// </summary>
internal sealed class AlarmTextFiller {
    private static readonly Regex TOKEN = new("@([0-9]{1,9})([BCDIORTWXY]?)(%[^@]+)@");
    private static readonly Regex LIST_CONVERSION = new(@"\A%[0-9]*t#(.+)\z", RegexOptions.Singleline);
    private static readonly Regex LIST_NUMBER = new(@"\A([0-9]{1,9})([BCDIWXYK]?)\z");
    private static readonly Regex HEX_OR_BINARY = new(@"\A%([0-9]{0,3})([xXb])\z");
    private static readonly Regex ANY_CONVERSION = new(@"%[-+ #0]*[0-9]*(?:\.[0-9]*)?[hlL]?([a-zA-Z])");

    /// <summary>A width or precision of four digits or more: no alarm text has one, and it would make a text of that size.</summary>
    private static readonly Regex HUGE_CONVERSION = new("%[^%a-zA-Z]*[0-9]{4}");
    private static readonly Regex PERCENT = new(@"\A%([-+ #0]*)([0-9]*)(\.([0-9]*))?[hlL]?([diouxXeEfFgGcrsa])(.*)\z",
            RegexOptions.Singleline);

    /// <summary>How deep texts of text lists may use other text lists, and how many texts one alarm text may look up.</summary>
    private const int MAX_DEPTH = 8;
    private const int MAX_LOOKUPS = 1000;

    private readonly List<Alarms.Blob> values;

    /// <summary>The bytes of a system diagnostics alarm, or null.</summary>
    private readonly byte[]? packed;
    private readonly TextLists? lists;
    private readonly long languageId;
    private int lookups;

    private AlarmTextFiller(List<Alarms.Blob> values, TextLists? lists, long languageId) {
        this.values = values;
        this.lists = lists;
        this.languageId = languageId;
        packed = values.Count > 1 && values.TrueForAll(value => value.RootId == 0) ? values[1].Value : null;
    }

    /// <summary>The text with its tokens filled in; one that cannot be stays as it is. Without lists those of text lists do.</summary>
    internal static string Fill(string text, List<Alarms.Blob> values, TextLists? lists, long languageId) {
        return new AlarmTextFiller(values, lists, languageId).Fill(text, 0);
    }

    private string Fill(string text, int depth) {
        return TOKEN.Replace(text, token => {
            int index = int.Parse(token.Groups[1].Value, CultureInfo.InvariantCulture);
            string element = token.Groups[2].Value;
            string conversion = token.Groups[3].Value;
            Match list = LIST_CONVERSION.Match(conversion);
            string? filled = list.Success ? Listed(index, element, list.Groups[1].Value, depth)
                    : ValueAt(index, element) is {} value ? Show(value, index, element, conversion) : null;
            return filled ?? token.Value;
        });
    }

    /// <summary>The size of an element type a token can name, as in <c>@5W%d@</c>; 0 for none.</summary>
    private static int ElementSize(string element) {
        return element switch {
            "B" or "C" or "Y" => 1,
            "W" or "I" => 2,
            "D" or "X" or "R" => 4,
            "O" => 8,
            _ => 0,
        };
    }

    /// <summary>
    /// A value by its number: bytes for an integer's element or an element of the packed values, else what
    /// <see cref="Alarms.AssociatedValue"/> returns; null without one.
    /// </summary>
    private object? ValueAt(int index, string element) {
        int size = ElementSize(element);
        if (packed != null) {
            return size == 0 || index < 1 || (long) index * size > packed.Length ? null : packed[((index - 1) * size)..(index * size)];
        }
        object? value = index < values.Count ? Alarms.AssociatedValue(values[index]) : null;
        if (size == 0 || Integer(value) is not {} number) {
            return value;
        }
        byte[] bytes = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(bytes, (long) number);
        return bytes[(8 - size)..];
    }

    private static BigInteger? Integer(object? value) {
        return value switch {
            bool flag => flag ? 1 : 0,
            long number => number,
            BigInteger big => big,
            _ => null,
        };
    }

    /// <summary>A value as the unsigned number of its bytes; null for one that is no integer.</summary>
    private BigInteger? Unsigned(object? value, int index) {
        if (value is byte[] bytes) {
            return new BigInteger(bytes, isUnsigned: true, isBigEndian: true);
        }
        return Integer(value) is {Sign: < 0} negative ? negative + (BigInteger.One << 8 * values[index].Value.Length) : Integer(value);
    }

    private string? Listed(int index, string element, string name, int depth) {
        if (lists == null || Unsigned(ValueAt(index, element), index) is not {} value || depth >= MAX_DEPTH || lookups >= MAX_LOOKUPS) {
            return null;
        }
        lookups++;
        long key = value > long.MaxValue ? -1 : (long) value;
        string? text;
        Match number = LIST_NUMBER.Match(name);
        if (number.Success) {
            long list = long.Parse(number.Groups[1].Value, CultureInfo.InvariantCulture);
            string from = number.Groups[2].Value;
            if (from is not ("" or "K")) {
                if (Unsigned(ValueAt((int) list, from), (int) list) is not {} named) {
                    return null;
                }
                list = named > long.MaxValue ? -1 : (long) named;
            }
            text = lists.Find(list, key, languageId);
        } else {
            text = lists.Find(name, key, languageId);
        }
        return text == null ? null : Fill(text, depth + 1);
    }

    /// <summary>A value as the conversion of a token shows it, or null.</summary>
    private string? Show(object value, int index, string element, string conversion) {
        Match kind = ANY_CONVERSION.Match(conversion);
        if (!kind.Success || HUGE_CONVERSION.IsMatch(conversion)) {
            return null;
        }
        char type = kind.Groups[1].Value[0];
        object shown = value;
        if (Unsigned(value, index) is {} number && "xXbuo".Contains(type)) {
            // Padded with zeros: system diagnostics texts show a MAC address as @35Y%2X@-@36Y%2X@.
            Match m = HEX_OR_BINARY.Match(conversion);
            if (m.Success) {
                string digits = Digits(number, type == 'b' ? 2 : 16);
                int width = m.Groups[1].Length == 0 ? 0 : int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                return (type == 'X' ? digits.ToUpperInvariant() : digits).PadLeft(width, '0');
            }
            shown = number;
        } else if (value is byte[] bytes) {
            if ("eEfFgG".Contains(type)) {
                switch (element) {
                    case "O":
                        shown = BinaryPrimitives.ReadDoubleBigEndian(bytes);
                        break;
                    case "R" or "X" or "D":
                        shown = (double) BinaryPrimitives.ReadSingleBigEndian(bytes);
                        break;
                    default:
                        return null;
                }
            } else if (type == 's') {
                shown = Printable(Encoding.Latin1.GetString(bytes));
            } else {
                shown = new BigInteger(bytes, isUnsigned: type is not ('d' or 'i'), isBigEndian: true);
            }
        }
        return Percent(conversion, shown);
    }

    private static string Printable(string text) {
        return string.Concat(text.Select(c => c < 0x20 || c is >= '\u007f' and <= '\u00a0' or '\u00ad' ? ' ' : c)).Trim(' ');
    }

    /// <summary>A number that is not negative in another base, in lower case.</summary>
    private static string Digits(BigInteger number, int radix) {
        if (radix == 10) {
            return number.ToString(CultureInfo.InvariantCulture);
        }
        StringBuilder output = new();
        do {
            output.Insert(0, "0123456789abcdef"[(int) (number % radix)]);
            number /= radix;
        } while (!number.IsZero);
        return output.ToString();
    }

    // --- Python's % operator with one value ------------------------------------------------------

    /// <summary><c>format % value</c> for a long, BigInteger, bool, double or string; null where Python raises.</summary>
    internal static string? Percent(string format, object value) {
        Match m = PERCENT.Match(format);
        if (!m.Success || m.Groups[6].Value.Contains('%')) { // a second conversion needs a tuple in Python
            return null;
        }
        string flags = m.Groups[1].Value;
        int width = m.Groups[2].Length == 0 ? 0 : int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        int precision = !m.Groups[3].Success ? -1 : m.Groups[4].Length == 0 ? 0
                : int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
        char type = m.Groups[5].Value[0];
        string sign = "";
        string body;
        switch (type) {
            case 'd' or 'i' or 'u' or 'o' or 'x' or 'X': {
                BigInteger? number = Integer(value);
                if (value is double whole && double.IsFinite(whole) && type is 'd' or 'i' or 'u') {
                    number = new BigInteger(whole); // rounds to zero
                }
                if (number == null) {
                    return null;
                }
                int radix = type == 'o' ? 8 : type is 'x' or 'X' ? 16 : 10;
                body = Digits(BigInteger.Abs(number.Value), radix).PadLeft(Math.Max(precision, 0), '0');
                body = type == 'X' ? body.ToUpperInvariant() : body;
                sign = Sign(number.Value.Sign < 0, flags) + (radix != 10 && flags.Contains('#') ? "0" + type : "");
                break;
            }
            case 'e' or 'E' or 'f' or 'F' or 'g' or 'G': {
                double d;
                if (Integer(value) is {} number) {
                    d = (double) number;
                } else if (value is double real) {
                    d = real;
                } else {
                    return null;
                }
                body = Real(Math.Abs(d), char.ToLowerInvariant(type), precision < 0 ? 6 : precision, flags.Contains('#'));
                body = char.IsUpper(type) ? body.ToUpperInvariant() : body;
                sign = Sign(!double.IsNaN(d) && double.IsNegative(d), flags);
                break;
            }
            default: {
                string? text = type == 'c' ? Character(value) : Text(value, type != 's');
                if (text == null) {
                    return null;
                }
                body = precision >= 0 && type != 'c' ? FirstCodePoints(text, precision) : text;
                flags = flags.Replace("0", "");
                break;
            }
        }
        int padding = Math.Max(0, width - sign.Length - CodePointCount(body));
        string filled = flags.Contains('-') ? sign + body + new string(' ', padding)
                : flags.Contains('0') ? sign + new string('0', padding) + body : new string(' ', padding) + sign + body;
        return filled + m.Groups[6].Value;
    }

    private static string Sign(bool negative, string flags) {
        return negative ? "-" : flags.Contains('+') ? "+" : flags.Contains(' ') ? " " : "";
    }

    private static int CodePointCount(string text) => text.CodePoints().Length;

    private static string FirstCodePoints(string text, int count) {
        int end = 0;
        for (; count > 0 && end < text.Length; count--) {
            end += char.IsSurrogatePair(text, end) ? 2 : 1;
        }
        return text[..end];
    }

    private static string? Character(object value) {
        if (Integer(value) is {} number) {
            return number.Sign < 0 || number > 0x10ffff ? null
                    : number <= 0xffff ? ((char) (int) number).ToString() : char.ConvertFromUtf32((int) number);
        }
        return value is string text && CodePointCount(text) == 1 ? text : null;
    }

    /// <summary>Python's <c>str()</c>, or <c>repr()</c>.</summary>
    private static string Text(object value, bool repr) {
        return value switch {
            bool flag => flag ? "True" : "False",
            double d => Repr(d),
            string text => repr ? "'" + text.Replace("\\", "\\\\").Replace("'", "\\'") + "'" : text,
            _ => J.ValueOf(value),
        };
    }

    /// <summary>Python's <c>repr()</c> of a float: the fewest digits that give it back.</summary>
    private static string Repr(double value) {
        if (!double.IsFinite(value)) {
            return double.IsNaN(value) ? "nan" : value > 0 ? "inf" : "-inf";
        }
        string sign = double.IsNegative(value) ? "-" : "";
        if (value == 0) {
            return sign + "0.0";
        }
        string[] parts = Math.Abs(value).ToString("R", CultureInfo.InvariantCulture).Split('E'); // 12.5, 0.00012 or 1.5E+20
        string[] halves = parts[0].Split('.');
        string shortest = string.Concat(halves);
        int exponent = halves[0].Length - 1 + (parts.Length > 1 ? int.Parse(parts[1], CultureInfo.InvariantCulture) : 0)
                - (shortest.Length - shortest.TrimStart('0').Length);
        shortest = shortest.Trim('0');
        if (Math.Abs(value) < 1e-4 || Math.Abs(value) >= 1e16) {
            return sign + shortest[0] + (shortest.Length > 1 ? "." + shortest[1..] : "") + Exponent(exponent);
        }
        if (exponent < 0) {
            return sign + "0." + new string('0', -exponent - 1) + shortest;
        }
        string digits = shortest.PadRight(exponent + 1, '0');
        return sign + digits[..(exponent + 1)] + "." + (digits.Length > exponent + 1 ? digits[(exponent + 1)..] : "0");
    }

    private static string Exponent(int exponent) {
        return (exponent < 0 ? "e-" : "e+") + Math.Abs(exponent).ToString("00", CultureInfo.InvariantCulture);
    }

    /// <summary>A float that is not negative times a power of ten, rounded half to even as C does, from its exact value.</summary>
    private static BigInteger Scaled(double value, int power) {
        long bits = BitConverter.DoubleToInt64Bits(value);
        int exponent = (int) (bits >>> 52 & 0x7ff);
        BigInteger numerator = (bits & 0xfffffffffffffL) | (exponent == 0 ? 0 : 1L << 52);
        BigInteger denominator = 1;
        exponent = Math.Max(exponent, 1) - 1075;
        if (exponent >= 0) {
            numerator <<= exponent;
        } else {
            denominator <<= -exponent;
        }
        if (power >= 0) {
            numerator *= BigInteger.Pow(10, power);
        } else {
            denominator *= BigInteger.Pow(10, -power);
        }
        BigInteger quotient = BigInteger.DivRem(numerator, denominator, out BigInteger rest);
        int half = (rest * 2).CompareTo(denominator);
        return half > 0 || half == 0 && !quotient.IsEven ? quotient + 1 : quotient;
    }

    /// <summary>A float that is not negative with so many decimals.</summary>
    private static string Fixed(double value, int decimals) {
        string digits = Scaled(value, decimals).ToString(CultureInfo.InvariantCulture).PadLeft(decimals + 1, '0');
        return decimals == 0 ? digits : digits[..^decimals] + "." + digits[^decimals..];
    }

    /// <summary>A float that is not negative as C's <c>%e</c>, <c>%f</c> or <c>%g</c> prints it.</summary>
    private static string Real(double value, char type, int precision, bool alternate) {
        if (!double.IsFinite(value)) {
            return double.IsNaN(value) ? "nan" : "inf";
        }
        if (type == 'f') {
            return Fixed(value, precision) + (alternate && precision == 0 ? "." : "");
        }
        int significant = type == 'e' ? precision + 1 : Math.Max(1, precision);
        int exponent = value == 0 ? 0 : (int) Math.Floor(Math.Log10(value)) - 1; // at most the real one
        string digits = new('0', significant);
        while (value != 0) {
            digits = Scaled(value, significant - 1 - exponent).ToString(CultureInfo.InvariantCulture);
            if (digits.Length <= significant) {
                break;
            }
            exponent++;
        }
        if (type == 'g' && exponent >= -4 && exponent < significant) {
            string plain = Fixed(value, significant - 1 - exponent);
            return alternate ? plain : WithoutTrailingZeros(plain);
        }
        string mantissa = digits[0] + (significant > 1 || alternate ? "." : "") + digits[1..];
        return (type == 'g' && !alternate ? WithoutTrailingZeros(mantissa) : mantissa) + Exponent(exponent);
    }

    private static string WithoutTrailingZeros(string number) {
        return number.Contains('.') ? number.TrimEnd('0').TrimEnd('.') : number;
    }
}
