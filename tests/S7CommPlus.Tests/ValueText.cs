using System.Globalization;
using System.Text;

namespace S7CommPlus;


/// <summary>
/// The one-line text form integration/value_text.py writes for an s7commplus value, from the
/// .NET value: 100 ns ticks are truncated to microseconds, as Python holds them.
/// </summary>
static class ValueText {

    internal static string Text(object value) {
        switch (value) {
            case bool b:
                return b ? "true" : "false";
            case long or ulong or int or System.Numerics.BigInteger:
                return Convert.ToString(value, CultureInfo.InvariantCulture)!;
            case float f:
                return "f:" + BitConverter.DoubleToInt64Bits(f).ToString("x16", CultureInfo.InvariantCulture);
            case double d:
                return "f:" + BitConverter.DoubleToInt64Bits(d).ToString("x16", CultureInfo.InvariantCulture);
            case string s:
                return Json(s);
            case byte[] raw:
                return "bytes:" + ByteWriter.Hex(raw);
            case TimeSpan span:
                return "td:" + span.Ticks / 10;
            case DateOnly date:
                return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            case TimeOnly time:
                return Time(time.Ticks);
            case DateTime dateTime:
                return dateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T" + Time(dateTime.TimeOfDay.Ticks);
            case System.Collections.IList list: {
                StringBuilder output = new StringBuilder("[");
                for (int i = 0; i < list.Count; i++) {
                    output.Append(i == 0 ? "" : ",").Append(Text(list[i]!));
                }
                return output.Append(']').ToString();
            }
            case System.Collections.IDictionary map: {
                StringBuilder output = new StringBuilder("{");
                bool first = true;
                foreach (System.Collections.DictionaryEntry entry in map) {
                    output.Append(first ? "" : ",").Append(entry.Key).Append(':').Append(Text(entry.Value!));
                    first = false;
                }
                return output.Append('}').ToString();
            }
            default:
                throw new ArgumentException("no text form for " + value);
        }
    }

    private static string Time(long ticks) {
        long seconds = ticks / TimeSpan.TicksPerSecond;
        string text = J.Format("%02d:%02d:%02d", seconds / 3600, seconds / 60 % 60, seconds % 60);
        long micros = ticks % TimeSpan.TicksPerSecond / 10;
        return micros == 0 ? text : text + J.Format(".%06d", micros);
    }

    /// <summary>Python's json.dumps of a string (ensure_ascii).</summary>
    private static string Json(string s) {
        StringBuilder output = new StringBuilder("\"");
        foreach (char c in s) {
            switch (c) {
                case '"': output.Append("\\\""); break;
                case '\\': output.Append("\\\\"); break;
                case '\n': output.Append("\\n"); break;
                case '\r': output.Append("\\r"); break;
                case '\t': output.Append("\\t"); break;
                case '\b': output.Append("\\b"); break;
                case '\f': output.Append("\\f"); break;
                default: output.Append(c < 0x20 || c > 0x7e ? J.Format("\\u%04x", (int) c) : c.ToString()); break;
            }
        }
        return output.Append('"').ToString();
    }
}
