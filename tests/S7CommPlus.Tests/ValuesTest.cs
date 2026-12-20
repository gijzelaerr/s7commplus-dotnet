using System.Numerics;
using Xunit;

namespace S7CommPlus;


/// <summary>Typed values against s7commplus.values (Resources/values.tsv, integration/value_vectors.py).</summary>
public class ValuesTest {
    private const int BOOL = 1, INT = 5, REAL = 8, DATE = 9, TOD = 10, TIME = 11, S5TIME = 12;
    private const int DT = 14, STRING = 19, ULINT = 49, LREAL = 48, USINT = 52, CHAR = 3, WCHAR = 61;
    private const int WSTRING = 62, LTIME = 64, LTOD = 65, LDT = 66;

    private static DateTime Ldt(int year, int month, int day, int hour, int minute, int second = 0, long nanos = 0) =>
        new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified).AddTicks(nanos / 100);

    [Fact]
    public void DecodeAndEncodeMatchPython() {
        int count = 0;
        foreach (string raw in TestSupport.ReadText("values.tsv").Split('\n')) {
            string line = raw.TrimEnd('\r'); // a Windows checkout may have CRLF line ends
            if (line.Length == 0) {
                continue;
            }
            string[] f = line.Split('\t');
            int sdt = int.Parse(f[0]);
            int length = int.Parse(f[1]);
            object value = Values.Decode(sdt, ByteWriter.Unhex(f[2]));
            Assert.True(f[4] == ValueText.Text(value), line + " gave " + ValueText.Text(value));
            if (f[3] == "1") {
                Assert.True(f[2] == ByteWriter.Hex(Values.Encode(sdt, value, length)), line);
            }
            count++;
        }
        Assert.Equal(82, count);
    }

    [Fact]
    public void DotNetTypes() {
        Assert.Equal(-12345L, Values.Decode(INT, ByteWriter.Unhex("cfc7")));
        Assert.Equal(ulong.MaxValue, Values.Decode(ULINT, ByteWriter.Unhex("ffffffffffffffff")));
        Assert.Equal(1.5f, Values.Decode(REAL, ByteWriter.Unhex("3fc00000")));
        Assert.Equal(TimeSpan.FromTicks(-10), Values.Decode(LTIME, ByteWriter.Unhex("fffffffffffffc17")));
        Assert.Equal(new TimeOnly(11_520_076_076_007L / 100), Values.Decode(LTOD, ByteWriter.Unhex("00000a7a3a0ad3e7")));
        Assert.Equal(Ldt(2262, 4, 11, 23, 47, 16, 854_775_807), Values.Decode(LDT, ByteWriter.Unhex("7fffffffffffffff")));
        // Other integral and numeric types are accepted where they fit.
        Assert.Equal("cfc7", ByteWriter.Hex(Values.Encode(INT, (short) -12345, 0)));
        Assert.Equal("cfc7", ByteWriter.Hex(Values.Encode(INT, new BigInteger(-12345), 0)));
        Assert.Equal("01", ByteWriter.Hex(Values.Encode(BOOL, 1, 0)));
        Assert.Equal("41", ByteWriter.Hex(Values.Encode(CHAR, "A", 0)));
        Assert.Equal("3fc00000", ByteWriter.Hex(Values.Encode(REAL, 1.5, 0)));
        Assert.Equal("4000000000000000", ByteWriter.Hex(Values.Encode(LREAL, 2, 0)));
        Assert.Equal("fffffa24", ByteWriter.Hex(Values.Encode(TIME, -1500, 0)));
        Assert.Equal("fffffffffffffc18", ByteWriter.Hex(Values.Encode(LTIME, TimeSpan.FromTicks(-10), 0)));
        Assert.Equal("05265bff", ByteWriter.Hex(Values.Encode(TOD, 86_399_999, 0)));
        Assert.Equal("1123", ByteWriter.Hex(Values.Encode(S5TIME, 12_300, 0)));
        Assert.Equal("7fffffffffffffff", ByteWriter.Hex(Values.Encode(LDT, long.MaxValue, 0)));
        // The raw bytes come back as a copy.
        byte[] raw = {1, 2};
        byte[] decoded = (byte[]) Values.Decode(20, raw);
        Assert.Equal(raw, decoded);
        Assert.NotSame(raw, decoded);
    }

    [Fact]
    public void EncodeRejectsWhatPythonRejects() {
        object[][] cases = {
            new object[] {BOOL, 2, 0}, new object[] {BOOL, "x", 0}, new object[] {BOOL, 1.0, 0}, new object[] {INT, 32768, 0},
            new object[] {INT, 1.0, 0}, new object[] {INT, true, 0}, new object[] {USINT, -1, 0},
            new object[] {ULINT, BigInteger.One << 64, 0}, new object[] {REAL, 1e39, 0}, new object[] {REAL, "1", 0},
            new object[] {LREAL, BigInteger.Pow(10, 400), 0}, new object[] {CHAR, "ab", 0}, new object[] {CHAR, "€", 0},
            new object[] {WCHAR, "😀", 0}, new object[] {STRING, "x", 0}, new object[] {STRING, "x", 255},
            new object[] {STRING, "abc", 2}, new object[] {STRING, "€", 5}, new object[] {STRING, 1, 5},
            new object[] {WSTRING, "x", 16383}, new object[] {WSTRING, "\ud800", 5},
            new object[] {DATE, new DateOnly(1989, 12, 31), 0}, new object[] {DATE, new DateOnly(2169, 1, 1), 0},
            new object[] {DATE, new DateTime(2000, 1, 1), 0}, new object[] {TIME, TimeSpan.FromTicks(1), 0},
            new object[] {TIME, TimeSpan.FromMilliseconds(1L << 31), 0}, new object[] {TIME, "1", 0},
            new object[] {S5TIME, 9991, 0}, new object[] {S5TIME, 10_000_000, 0}, new object[] {S5TIME, -10, 0},
            new object[] {TOD, new TimeOnly(10), 0}, new object[] {TOD, 86_400_000, 0}, new object[] {LTOD, -1, 0},
            new object[] {LDT, new DateTime(1969, 12, 31, 23, 59, 0), 0},
            new object[] {LDT, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), 0}, new object[] {LDT, -1, 0},
            new object[] {DT, new DateTime(1989, 12, 31), 0}, new object[] {DT, new DateTime(2090, 1, 1), 0},
            new object[] {DT, new DateTime(2026, 1, 1).AddTicks(10), 0}, new object[] {DT, DateTimeOffset.Now, 0},
            new object[] {20, 1, 0},
        };
        foreach (object[] c in cases) {
            bool refused = false;
            try {
                Values.Encode((int) c[0], c[1], (int) c[2]);
            } catch (ArgumentException) {
                refused = true;
            }
            Assert.True(refused, c[0] + " " + c[1]);
        }
        ArgumentException zoned = Assert.ThrowsAny<ArgumentException>(
            () => Values.Encode(LDT, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), 0));
        Assert.Contains("stores no time zone", zoned.Message);
    }

    [Fact]
    public void MemberPath() {
        Assert.Equal(new List<object> {"arr", new Values.Index(new[] {1}), "x"}, Values.MemberPath("DB.s", "DB.s.arr[1].x"));
        Assert.Equal(new List<object> {new Values.Index(new[] {-2})}, Values.MemberPath("DB.a", "DB.a[-2]"));
        Assert.Equal(new List<object> {new Values.Index(new[] {0, 2})}, Values.MemberPath("DB.m", "DB.m[0,2]"));
        Assert.ThrowsAny<ArgumentException>(() => Values.MemberPath("DB.s", "DB.s]x"));
        Assert.True(Values.IsMember("DB.s", "DB.s.a") && Values.IsMember("DB.s", "DB.s[1]"));
        Assert.True(!Values.IsMember("DB.s", "DB.sx") && !Values.IsMember("DB.s", "DB.s"));
    }

    private static List<KeyValuePair<string, object>> Leaves(params object[] pairs) {
        List<KeyValuePair<string, object>> output = new();
        for (int i = 0; i < pairs.Length; i += 2) {
            output.Add(KeyValuePair.Create((string) pairs[i], pairs[i + 1]));
        }
        return output;
    }

    private static List<KeyValuePair<string, object>> Dtl(string prefix, params long[] fields) {
        List<KeyValuePair<string, object>> output = new();
        for (int i = 0; i < fields.Length; i++) {
            output.Add(KeyValuePair.Create(prefix + "." + Values.DTL_MEMBERS[i], (object) fields[i]));
        }
        return output;
    }

    [Fact]
    public void AssembleArraysStructsAndDtl() {
        Assert.Equal("[[1,2],[3,4]]", ValueText.Text(Values.Assemble("T.arr2d",
                Leaves("T.arr2d[0,0]", 1L, "T.arr2d[0,1]", 2L, "T.arr2d[1,0]", 3L, "T.arr2d[1,1]", 4L))));
        Assert.Equal("[\"a\",\"b\"]", ValueText.Text(Values.Assemble("T.neg", Leaves("T.neg[0]", "b", "T.neg[-1]", "a"))));
        Assert.Equal("[{a:0,b:{c:f:3fe0000000000000}},{a:11,b:{c:f:3ff8000000000000}}]", ValueText.Text(Values.Assemble(
                "T.u", Leaves("T.u[1].a", 11L, "T.u[0].a", 0L, "T.u[0].b.c", 0.5, "T.u[1].b.c", 1.5))));
        Assert.Equal(Ldt(2026, 10, 8, 7, 48, 1, 250_000_999),
                Values.Assemble("T.d", Dtl("T.d", 2026, 10, 8, 5, 7, 48, 1, 250_000_999)));
        object invalid = Values.Assemble("T.d", Dtl("T.d", 2026, 13, 8, 5, 7, 48, 1, 0));
        Assert.Equal(13L, ((Dictionary<string, object>) invalid)["MONTH"]); // not a date: stays a dictionary
        Assert.ThrowsAny<ArgumentException>(() => Values.Assemble("T.s", Leaves("T.s.a", 1L, "T.s.a.b", 2L)));
        Assert.ThrowsAny<ArgumentException>(() => Values.Assemble("T.s", Leaves("T.s", 1L)));
    }

    private static readonly List<string> ARRAY_NAMES = new() {"T.m[0,0]", "T.m[0,1]", "T.m[0,2]", "T.m[1,0]", "T.m[1,1]", "T.m[1,2]"};

    private static Dictionary<object, object> Map(params object[] pairs) {
        Dictionary<object, object> output = new();
        for (int i = 0; i < pairs.Length; i += 2) {
            output[pairs[i]] = pairs[i + 1];
        }
        return output;
    }

    private static Dictionary<string, object> Named(params object[] pairs) {
        Dictionary<string, object> output = new();
        for (int i = 0; i < pairs.Length; i += 2) {
            output[(string) pairs[i]] = pairs[i + 1];
        }
        return output;
    }

    private static List<object> List(params object[] items) => new(items);

    [Fact]
    public void SplitInvertsAssemble() {
        List<string> names = new() {"T.u[0].a", "T.u[0].b.c", "T.u[1].a", "T.u[1].b.c"};
        Assert.Equal(Named("T.u[0].a", 1, "T.u[0].b.c", 0.5, "T.u[1].a", 2, "T.u[1].b.c", 1.5), Values.Split("T.u",
                List(Map("a", 1, "b", Map("c", 0.5)), Map("a", 2, "b", Map("c", 1.5))), names));
        Assert.Equal(Named("T.m[0,0]", 1, "T.m[0,1]", 2, "T.m[0,2]", 3, "T.m[1,0]", 4, "T.m[1,1]", 5, "T.m[1,2]", 6),
                Values.Split("T.m", List(List(1, 2, 3), List(4, 5, 6)), ARRAY_NAMES));
        Assert.Equal(Named("T.n[-1]", 7, "T.n[0]", 8), Values.Split("T.n", List(7, 8), new[] {"T.n[-1]", "T.n[0]"}));
    }

    [Fact]
    public void SplitAcceptsPartialMapsAndIndexKeys() {
        List<string> names = new() {"T.s.a", "T.s.b.c", "T.s.f[0]", "T.s.f[1]"};
        Assert.Equal(Named("T.s.b.c", 1.0), Values.Split("T.s", Map("b", Map("c", 1.0)), names));
        Assert.Equal(Named("T.s.f[1]", true), Values.Split("T.s", Map("f", Map(1, true)), names));
        Assert.Equal(Named("T.m[1,2]", 9), Values.Split("T.m", Map(new[] {1, 2}, 9), ARRAY_NAMES));
    }

    private static readonly List<string> DTL_NAMES = DtlNames();

    private static List<string> DtlNames() {
        List<string> names = new();
        foreach (string member in Values.DTL_MEMBERS) {
            names.Add("T.s.stamp." + member);
        }
        names.Add("T.s.t.a");
        names.Add("T.s.t.b");
        return names;
    }

    [Fact]
    public void SplitTakesADateTimeForADtlOnly() {
        List<string> names = DTL_NAMES.GetRange(0, 8);
        Dictionary<string, object> split = Values.Split("T.s", Map("stamp", Ldt(2026, 10, 4, 7, 48, 1, 250_000_100)), names);
        Assert.Equal(1L, split["T.s.stamp.WEEKDAY"]); // a Sunday
        Assert.Equal(250_000_100L, split["T.s.stamp.NANOSECOND"]);
        Assert.Equal(2026L, split["T.s.stamp.YEAR"]);
        DateTime when = Ldt(2026, 10, 8, 7, 48);
        foreach (Dictionary<object, object> value in new[] {Map("t", when), Map("stamp", when, "t", when), Map("t", when, "stamp", when)}) {
            ArgumentException e = Assert.ThrowsAny<ArgumentException>(() => Values.Split("T.s", value, DTL_NAMES));
            Assert.Contains("T.s.t is a struct; give a dictionary, got DateTime", e.Message);
        }
        ArgumentException early = Assert.ThrowsAny<ArgumentException>(
            () => Values.Split("T.s", Map("stamp", Ldt(1969, 12, 31, 23, 59)), DTL_NAMES));
        Assert.Contains("DTL holds 1970-01-01 to 2262-04-11", early.Message);
    }

    [Fact]
    public void SplitRejectsMismatchedValues() {
        List<string> names = new() {"T.s.a", "T.s.f[0]", "T.s.f[1]"};
        object[][] cases = {
            new object[] {Map("a", 1, "typo", 2), "no member or element typo"},
            new object[] {Map("f", List(true)), "has 2 elements, got 1"},
            new object[] {Map("f", true), "is an array"},
            new object[] {List(1, 2), "is a struct"},
        };
        foreach (object[] c in cases) {
            ArgumentException e = Assert.ThrowsAny<ArgumentException>(() => Values.Split("T.s", c[0], names));
            Assert.Contains((string) c[1], e.Message);
        }
        ArgumentException wrong = Assert.ThrowsAny<ArgumentException>(
            () => Values.Split("T.m", List(List(1, 2), List(3, 4)), ARRAY_NAMES));
        Assert.Contains("dimension 2 has 3 elements", wrong.Message);
    }
}
