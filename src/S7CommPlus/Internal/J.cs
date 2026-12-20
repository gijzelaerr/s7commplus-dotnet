using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace S7CommPlus;

/// <summary>Small helpers with the semantics of the Java library calls the port came from.</summary>
internal static class J
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    public static long NanoTime() => (long)(Clock.ElapsedTicks * (1_000_000_000.0 / Stopwatch.Frequency));

    public static T[] CopyOfRange<T>(T[] data, int from, int to)
    {
        if (from < 0 || from > data.Length || from > to)
        {
            throw new ArgumentOutOfRangeException(nameof(from));
        }
        var result = new T[to - from];
        Array.Copy(data, from, result, 0, Math.Min(to, data.Length) - from);
        return result;
    }

    public static T[] CopyOf<T>(T[] data, int length)
    {
        var result = new T[length];
        Array.Copy(data, result, Math.Min(length, data.Length));
        return result;
    }

    public static bool ArrayEquals<T>(T[]? a, T[]? b) =>
        a == null ? b == null : b != null && a.AsSpan().SequenceEqual(b);

    public static int ArrayHashCode(byte[]? data)
    {
        if (data == null)
        {
            return 0;
        }
        int hash = 1;
        foreach (byte b in data)
        {
            hash = 31 * hash + (sbyte)b;
        }
        return hash;
    }

    public static List<T> ListOf<T>(params T[] items) => new(items);

    public static T[][] NewArray<T>(int a, int b)
    {
        var output = new T[a][];
        for (int i = 0; i < a; i++)
        {
            output[i] = new T[b];
        }
        return output;
    }

    public static T[][][] NewArray<T>(int a, int b, int c)
    {
        var output = new T[a][][];
        for (int i = 0; i < a; i++)
        {
            output[i] = NewArray<T>(b, c);
        }
        return output;
    }

    public static List<T> ListCopyOf<T>(IEnumerable<T> items) => new(items);

    public static HashSet<T> SetOf<T>(params T[] items) => new(items);

    public static HashSet<T> SetCopyOf<T>(IEnumerable<T> items) => new(items);

    public static Dictionary<K, V> MapCopyOf<K, V>(IDictionary<K, V> items) where K : notnull => new(items);

    public static void Sort<T>(List<T> list) => list.Sort();

    public static void Sort<T>(List<T> list, Comparison<T> comparison) => list.Sort(comparison);

    public static int FloorMod(int a, int b) => ((a % b) + b) % b;

    public static long FloorMod(long a, long b) => ((a % b) + b) % b;

    public static long FloorDiv(long a, long b) => (long)Math.Floor((decimal)a / b);

    public static long AddExact(long a, long b) => checked(a + b);

    public static int Compare(long a, long b) => a.CompareTo(b);

    public static int CompareUnsigned(long a, long b) => ((ulong)a).CompareTo((ulong)b);

    public static long DivideUnsigned(long a, long b) => (long)((ulong)a / (ulong)b);

    public static long RemainderUnsigned(long a, long b) => (long)((ulong)a % (ulong)b);

    public static int RotateRight(int value, int distance) => (int)BitOperations.RotateRight((uint)value, distance);

    public static int RotateLeft(int value, int distance) => (int)BitOperations.RotateLeft((uint)value, distance);

    public static string LongToString(long value) => value.ToString(CultureInfo.InvariantCulture);

    public static string LongToString(long value, int radix) => radix switch
    {
        10 => LongToString(value),
        16 => value < 0 ? "-" + ((ulong)(-value)).ToString("x", CultureInfo.InvariantCulture) : value.ToString("x", CultureInfo.InvariantCulture),
        _ => throw new NotSupportedException("radix " + radix),
    };

    public static string ToUnsignedString(long value) => ((ulong)value).ToString(CultureInfo.InvariantCulture);

    public static string ToHexString(long value) => ((ulong)value).ToString("x", CultureInfo.InvariantCulture);

    public static string ToHexString(int value) => ((uint)value).ToString("x", CultureInfo.InvariantCulture);

    public static string ValueOf(object? value) => value switch
    {
        null => "null",
        bool b => b ? "true" : "false",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "null",
    };

    private static bool AllDigits(string text, int start, int radix)
    {
        if (start >= text.Length)
        {
            return false;
        }
        for (int i = start; i < text.Length; i++)
        {
            if (Digit(text[i], radix) < 0)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>As Java's <c>Long.parseLong</c>: an optional sign and digits, else <see cref="FormatException"/>.</summary>
    public static long ParseLong(string text, int radix = 10)
    {
        int start = text.Length > 0 && (text[0] == '-' || text[0] == '+') ? 1 : 0;
        if (!AllDigits(text, start, radix))
        {
            throw new FormatException("For input string: \"" + text + "\"");
        }
        System.Numerics.BigInteger value = 0;
        for (int i = start; i < text.Length; i++)
        {
            value = value * radix + Digit(text[i], radix);
        }
        if (text[0] == '-')
        {
            value = -value;
        }
        if (value < long.MinValue || value > long.MaxValue)
        {
            throw new FormatException("For input string: \"" + text + "\"");
        }
        return (long)value;
    }

    public static int ParseInt(string text, int radix = 10)
    {
        long value = ParseLong(text, radix);
        if (value < int.MinValue || value > int.MaxValue)
        {
            throw new FormatException("For input string: \"" + text + "\"");
        }
        return (int)value;
    }

    public static long ParseUnsignedLong(string text, int radix = 10)
    {
        int start = text.Length > 0 && text[0] == '+' ? 1 : 0;
        if (!AllDigits(text, start, radix))
        {
            throw new FormatException("For input string: \"" + text + "\"");
        }
        System.Numerics.BigInteger value = 0;
        for (int i = start; i < text.Length; i++)
        {
            value = value * radix + Digit(text[i], radix);
        }
        if (value > ulong.MaxValue)
        {
            throw new FormatException("For input string: \"" + text + "\"");
        }
        return (long)(ulong)value;
    }

    public static int Digit(char c, int radix)
    {
        int value = c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'a' and <= 'z' => c - 'a' + 10,
            >= 'A' and <= 'Z' => c - 'A' + 10,
            _ => -1,
        };
        return value < radix ? value : -1;
    }

    public static char ForDigit(int digit, int radix) => digit < 10 ? (char)('0' + digit) : (char)('a' + digit - 10);

    public static T RequireNonNull<T>(T? value) where T : class => value ?? throw new ArgumentNullException(nameof(value));

    public static T RequireNonNull<T>(T? value, string message) where T : class => value ?? throw new ArgumentNullException(message);

    public static string NewString(byte[] data, Encoding encoding) => encoding.GetString(data);

    public static string NewString(byte[] data, int offset, int length, Encoding encoding) => encoding.GetString(data, offset, length);

    public static string NewString(char[] chars) => new(chars);

    /// <summary>Java's <c>String.format</c> for the conversions the port uses (%s %d %x %X %f %%, flags 0 and -, width, precision).</summary>
    public static string Format(string format, params object?[] args)
    {
        var output = new StringBuilder();
        int argument = 0;
        var spec = new Regex(@"%([-0+,]*)(\d+)?(?:\.(\d+))?([sdxXfnc%b])");
        int last = 0;
        foreach (Match m in spec.Matches(format))
        {
            output.Append(format, last, m.Index - last);
            last = m.Index + m.Length;
            string flags = m.Groups[1].Value;
            int width = m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
            int precision = m.Groups[3].Success ? int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) : -1;
            char conversion = m.Groups[4].Value[0];
            string text;
            switch (conversion)
            {
                case '%':
                    output.Append('%');
                    continue;
                case 'n':
                    output.Append('\n');
                    continue;
                default:
                    object? value = args[argument++];
                    text = conversion switch
                    {
                        's' => precision >= 0 ? ValueOf(value)[..Math.Min(precision, ValueOf(value).Length)] : ValueOf(value),
                        'b' => value is bool b ? (b ? "true" : "false") : (value != null ? "true" : "false"),
                        'c' => ValueOf(value),
                        'd' => flags.Contains(',') ? Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString("#,0", CultureInfo.InvariantCulture)
                            : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
                        'x' or 'X' => Hex(value, conversion == 'X'),
                        _ => Convert.ToDouble(value, CultureInfo.InvariantCulture).ToString("F" + (precision < 0 ? 6 : precision), CultureInfo.InvariantCulture),
                    };
                    break;
            }
            if (text.Length < width)
            {
                if (flags.Contains('-'))
                {
                    text = text.PadRight(width);
                }
                else if (flags.Contains('0'))
                {
                    bool negative = text.StartsWith('-');
                    text = negative ? "-" + text[1..].PadLeft(width - 1, '0') : text.PadLeft(width, '0');
                }
                else
                {
                    text = text.PadLeft(width);
                }
            }
            output.Append(text);
        }
        output.Append(format, last, format.Length - last);
        return output.ToString();
    }

    private static string Hex(object? value, bool upper)
    {
        string text = value switch
        {
            byte b => b.ToString("x", CultureInfo.InvariantCulture),
            sbyte b => ((byte)b).ToString("x", CultureInfo.InvariantCulture),
            short s => ((ushort)s).ToString("x", CultureInfo.InvariantCulture),
            int i => ((uint)i).ToString("x", CultureInfo.InvariantCulture),
            long l => ((ulong)l).ToString("x", CultureInfo.InvariantCulture),
            uint u => u.ToString("x", CultureInfo.InvariantCulture),
            ulong u => u.ToString("x", CultureInfo.InvariantCulture),
            System.Numerics.BigInteger big => big.ToString("x", CultureInfo.InvariantCulture).TrimStart('0') is { Length: > 0 } t ? t : "0",
            _ => throw new FormatException("%x of " + value?.GetType()),
        };
        return upper ? text.ToUpperInvariant() : text;
    }
}

/// <summary>Extension methods with the semantics of the Java collection and string calls the port came from.</summary>
internal static class JExtensions
{
    public static T Get<T>(this IList<T> list, int index) => list[index];

    public static void Set<T>(this IList<T> list, int index, T value) => list[index] = value;

    public static V? Get<K, V>(this IDictionary<K, V> map, K key) where K : notnull where V : class =>
        map.TryGetValue(key, out V? value) ? value : default;

    public static V? Get<K, V>(this Dictionary<K, V> map, K key) where K : notnull where V : class =>
        map.TryGetValue(key, out V? value) ? value : default;

    public static V? Get<K, V>(this SortedDictionary<K, V> map, K key) where K : notnull where V : class =>
        map.TryGetValue(key, out V? value) ? value : default;

    public static V? Get<K, V>(this IReadOnlyDictionary<K, V> map, K key) where K : notnull where V : class =>
        map.TryGetValue(key, out V? value) ? value : default;

    public static V? Put<K, V>(this IDictionary<K, V> map, K key, V value) where K : notnull
    {
        map.TryGetValue(key, out V? previous);
        map[key] = value;
        return previous;
    }

    public static V GetOrDefault<K, V>(this IDictionary<K, V> map, K key, V fallback) where K : notnull =>
        map.TryGetValue(key, out V? value) ? value : fallback;

    public static V GetOrDefault<K, V>(this IReadOnlyDictionary<K, V> map, K key, V fallback) where K : notnull =>
        map.TryGetValue(key, out V? value) ? value : fallback;

    public static int Size<T>(this ICollection<T> items) => items.Count;

    public static int Size<T>(this IReadOnlyCollection<T> items) => items.Count;

    public static bool IsEmpty<T>(this ICollection<T> items) => items.Count == 0;

    public static bool IsEmpty<T>(this IReadOnlyCollection<T> items) => items.Count == 0;

    public static bool IsEmpty(this string text) => text.Length == 0;

    public static K GetKey<K, V>(this KeyValuePair<K, V> entry) => entry.Key;

    public static V GetValue<K, V>(this KeyValuePair<K, V> entry) => entry.Value;

    public static string JSubstring(this string text, int start) => text[start..];

    public static string JSubstring(this string text, int start, int end) => text[start..end];

    public static StringBuilder JSubstring(this StringBuilder text, int start) => new(text.ToString()[start..]);

    public static bool JStartsWith(this string text, string prefix) => text.StartsWith(prefix, StringComparison.Ordinal);

    public static bool JStartsWith(this string text, string prefix, int offset) =>
        offset >= 0 && offset <= text.Length && text.AsSpan(offset).StartsWith(prefix, StringComparison.Ordinal);

    public static bool JEndsWith(this string text, string suffix) => text.EndsWith(suffix, StringComparison.Ordinal);

    public static int JIndexOf(this string text, string value) => text.IndexOf(value, StringComparison.Ordinal);

    public static int JIndexOf(this string text, string value, int start) => text.IndexOf(value, start, StringComparison.Ordinal);

    public static int JIndexOf(this string text, char value) => text.IndexOf(value);

    public static int JIndexOf(this string text, char value, int start) => text.IndexOf(value, start);

    public static int JIndexOf<T>(this IList<T> list, T value) => list.IndexOf(value);

    /// <summary>Java's <c>String.split(regex)</c>: trailing empty strings removed.</summary>
    public static string[] JSplit(this string text, string regex) => JSplit(text, regex, 0);

    public static string[] JSplit(this string text, string regex, int limit)
    {
        if (text.Length == 0)
        {
            return [""];
        }
        string[] parts = limit > 0 ? new Regex(regex).Split(text, limit) : Regex.Split(text, regex);
        var list = new List<string>(parts);
        if (limit == 0)
        {
            while (list.Count > 0 && list[^1].Length == 0)
            {
                list.RemoveAt(list.Count - 1);
            }
        }
        return list.ToArray();
    }

    public static string JReplaceAll(this string text, string regex, string replacement) => Regex.Replace(text, regex, replacement);

    public static bool JMatches(this string text, string regex) => Regex.IsMatch(text, "^(?:" + regex + ")$");

    public static byte[] JGetBytes(this string text, Encoding encoding) => encoding.GetBytes(text);

    /// <summary>Python's <c>str.strip()</c>: also strips U+001C to U+001F, which .NET's <c>Trim</c> keeps.</summary>
    public static string PyStrip(this string text) =>
        text.Trim().Trim('\u001c', '\u001d', '\u001e', '\u001f') is var once && once.Length != text.Length ? PyStrip(once) : once;

    /// <summary>Java's <c>String.codePoints</c>: a lone surrogate counts as its own code point.</summary>
    public static int[] CodePoints(this string text)
    {
        var output = new List<int>(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (i + 1 < text.Length && char.IsSurrogatePair(text[i], text[i + 1]))
            {
                output.Add(char.ConvertToUtf32(text[i], text[i + 1]));
                i++;
            }
            else
            {
                output.Add(text[i]);
            }
        }
        return output.ToArray();
    }

    /// <summary>Java's <c>String.indexOf(int)</c> for a code point.</summary>
    public static int JIndexOf(this string text, int codePoint) =>
        codePoint < 0x10000 ? text.IndexOf((char)codePoint) : text.IndexOf(char.ConvertFromUtf32(codePoint), StringComparison.Ordinal);
}

/// <summary>Java's <c>Map.get</c> on maps of value types: null when the key is missing.</summary>
internal static class JStructExtensions
{
    public static V? Get<K, V>(this IDictionary<K, V> map, K key) where K : notnull where V : struct =>
        map.TryGetValue(key, out V value) ? value : null;

    public static V? Get<K, V>(this Dictionary<K, V> map, K key) where K : notnull where V : struct =>
        map.TryGetValue(key, out V value) ? value : null;

    public static V? Get<K, V>(this SortedDictionary<K, V> map, K key) where K : notnull where V : struct =>
        map.TryGetValue(key, out V value) ? value : null;

    public static V? Get<K, V>(this IReadOnlyDictionary<K, V> map, K key) where K : notnull where V : struct =>
        map.TryGetValue(key, out V value) ? value : null;
}

/// <summary>Java collection methods the port still calls.</summary>
internal static class JCollectionExtensions
{
    public static void AddAll<T>(this ICollection<T> target, IEnumerable<T> items)
    {
        if (target is List<T> list)
        {
            list.AddRange(items);
            return;
        }
        if (target is HashSet<T> set)
        {
            set.UnionWith(items);
            return;
        }
        foreach (T item in items.ToList())
        {
            target.Add(item);
        }
    }

    public static void AddAll<T>(this LinkedList<T> target, IEnumerable<T> items)
    {
        foreach (T item in items)
        {
            target.AddLast(item);
        }
    }

    public static bool ContainsAll<T>(this IEnumerable<T> items, IEnumerable<T> required)
    {
        var present = items as ISet<T> ?? new HashSet<T>(items);
        return required.All(present.Contains);
    }

    public static ICollection<K> KeySet<K, V>(this Dictionary<K, V> map) where K : notnull => map.Keys;

    public static IEnumerable<KeyValuePair<K, V>> EntrySet<K, V>(this IDictionary<K, V> map) where K : notnull => map;

    public static void PutAll<K, V>(this IDictionary<K, V> map, IEnumerable<KeyValuePair<K, V>> items) where K : notnull
    {
        foreach (KeyValuePair<K, V> item in items)
        {
            map[item.Key] = item.Value;
        }
    }

    public static V ComputeIfAbsent<K, V>(this IDictionary<K, V> map, K key, Func<K, V> create) where K : notnull
    {
        if (!map.TryGetValue(key, out V? value))
        {
            value = create(key);
            map[key] = value;
        }
        return value;
    }

    public static V? PutIfAbsent<K, V>(this IDictionary<K, V> map, K key, V value) where K : notnull where V : class
    {
        if (map.TryGetValue(key, out V? existing))
        {
            return existing;
        }
        map[key] = value;
        return null;
    }

    public static void ForEach<K, V>(this IDictionary<K, V> map, Action<K, V> action) where K : notnull
    {
        foreach (KeyValuePair<K, V> entry in map.ToList())
        {
            action(entry.Key, entry.Value);
        }
    }

    public static void ForEach<T>(this IEnumerable<T> items, Action<T> action)
    {
        foreach (T item in items)
        {
            action(item);
        }
    }

    public static T RemoveFirst<T>(this LinkedList<T> list)
    {
        T value = list.First!.Value;
        list.RemoveFirst();
        return value;
    }

    public static T RemoveLast<T>(this List<T> list)
    {
        T value = list[^1];
        list.RemoveAt(list.Count - 1);
        return value;
    }

    public static T GetFirst<T>(this IList<T> list) => list[0];

    public static T GetLast<T>(this IList<T> list) => list[^1];

    public static List<T> SubList<T>(this List<T> list, int from, int to) => list.GetRange(from, to - from);
}

/// <summary>Set equality for sets of sets, as Java's <c>Set.equals</c>.</summary>
internal sealed class SetComparer<T> : IEqualityComparer<HashSet<T>>
{
    public static readonly SetComparer<T> Instance = new();

    public bool Equals(HashSet<T>? a, HashSet<T>? b) => a == null ? b == null : b != null && a.SetEquals(b);

    public int GetHashCode(HashSet<T> set)
    {
        int hash = 0;
        foreach (T item in set)
        {
            hash += item?.GetHashCode() ?? 0;
        }
        return hash;
    }
}

/// <summary>Overloads that settle which Java shim applies to the concrete collections.</summary>
internal static class JConcreteExtensions
{
    public static int Size<T>(this List<T> items) => items.Count;

    public static int Size<T>(this HashSet<T> items) => items.Count;

    public static int Size<T>(this LinkedList<T> items) => items.Count;

    public static int Size<K, V>(this Dictionary<K, V> items) where K : notnull => items.Count;

    public static int Size<K, V>(this SortedDictionary<K, V> items) where K : notnull => items.Count;

    public static bool IsEmpty<T>(this List<T> items) => items.Count == 0;

    public static bool IsEmpty<T>(this HashSet<T> items) => items.Count == 0;

    public static bool IsEmpty<T>(this LinkedList<T> items) => items.Count == 0;

    public static bool IsEmpty<K, V>(this Dictionary<K, V> items) where K : notnull => items.Count == 0;

    public static bool IsEmpty<K, V>(this SortedDictionary<K, V> items) where K : notnull => items.Count == 0;

    public static V GetOrDefault<K, V>(this Dictionary<K, V> map, K key, V fallback) where K : notnull =>
        map.TryGetValue(key, out V? value) ? value : fallback;

    public static V GetOrDefault<K, V>(this SortedDictionary<K, V> map, K key, V fallback) where K : notnull =>
        map.TryGetValue(key, out V? value) ? value : fallback;
}

/// <summary>Java's <c>Deque</c> and <c>Collection.removeIf</c> on linked lists.</summary>
internal static class JDequeExtensions
{
    public static void Push<T>(this LinkedList<T> list, T value) => list.AddFirst(value);

    public static T Pop<T>(this LinkedList<T> list)
    {
        T value = list.First!.Value;
        list.RemoveFirst();
        return value;
    }

    public static T Peek<T>(this LinkedList<T> list) => list.First!.Value;

    public static T? PollFirst<T>(this LinkedList<T> list) where T : class
    {
        if (list.First == null)
        {
            return null;
        }
        T value = list.First.Value;
        list.RemoveFirst();
        return value;
    }

    public static bool RemoveIf<T>(this LinkedList<T> list, Func<T, bool> predicate)
    {
        bool removed = false;
        for (LinkedListNode<T>? node = list.First; node != null;)
        {
            LinkedListNode<T>? next = node.Next;
            if (predicate(node.Value))
            {
                list.Remove(node);
                removed = true;
            }
            node = next;
        }
        return removed;
    }
}
