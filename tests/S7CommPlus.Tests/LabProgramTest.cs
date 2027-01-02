using Xunit;

namespace S7CommPlus;

/// <summary>Replies of real CPUs (Resources/lab_program.txt), and the text lists in alarm texts.</summary>
public class LabProgramTest {
    private static Dictionary<string, byte[]> Replies() {
        return TestSupport.ReadText("lab_program.txt").Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => line[0] != '#')
                .Select(line => line.TrimEnd('\r').Split('\t')).ToDictionary(fields => fields[0], fields => TestSupport.Unhex(fields[2]));
    }

    private static string? Variables(int what, byte[] reply) => OracleProgram.Answer("cpuvars", new ByteWriter().U8(what).Bytes(reply).ToByteArray());

    private static string? Memory(byte[] memory, byte[] card) {
        return Variables(2, new ByteWriter().U16(memory.Length).Bytes(memory).Bytes(card).ToByteArray());
    }

    [Fact]
    public void CpuVariables() {
        Dictionary<string, byte[]> replies = Replies();
        Assert.Equal("250/2000/524288/-/-/-/-/-", Variables(1, replies["CPU 1511-1 PN limits and what is free"]));
        Assert.Equal("40/400/102400/-/50/50/-/-", Variables(1, replies["CPU 1211C limits"]));
        Assert.Equal("1000000/1000000/2000000/0/150000000", Variables(0, replies["CPU 1211C cycle time"]));
        Assert.Equal("1048576:250183/76800:28801/-/-/14336:1656", Memory(replies["CPU 1211C memory"], replies["CPU 1211C memory card"]));
        Assert.StartsWith("4204544:", Memory(replies["CPU 1511-1 PN memory"], replies["CPU 1511-1 PN memory card"]));
    }

    /// <summary>An S7-1500 sends its languages as an array with the flags 0x20, an S7-1200 only as the objects of their texts.</summary>
    [Fact]
    public void LanguagesAndTraces() {
        Dictionary<string, byte[]> replies = Replies();
        Assert.Equal([1031], TextLibrary.Languages(Explored.Parse(replies["CPU 1211C languages"], true)));
        Assert.Equal([1031, 1033], TextLibrary.Languages(Explored.Parse(replies["CPU 1511-1 PN languages"], true)));
        Assert.Empty(Traces.ToTraces(Explored.Parse(replies["CPU 1511-1 PN trace jobs"], true)));
    }

    [Fact]
    public void TextListsInAlarmTexts() {
        List<Alarms.Blob> values = [new Alarms.Blob(0x02000004L, [0, 8])];
        TextLists lists = new([1031], [new TextList(2, 1031, new Dictionary<int, string> {[4] = "STOP", [8] = "RUN @1%d@"}),
            new TextList(3, 0, new Dictionary<int, string> {[8] = "@0%t#3@"})], new Dictionary<string, int> {["Modes"] = 2});
        Assert.Equal("@1%t#2K@ @1%t#Modes@", AlarmTextFiller.Fill("@1%t#2K@ @1%t#Modes@", values, lists, 1031));
        Assert.Equal("RUN @1%d@, RUN @1%d@", AlarmTextFiller.Fill("@0%t#2K@, @0%t#Modes@", values, lists, 1031));
        Assert.Equal("@0%t#9@", AlarmTextFiller.Fill("@0%t#9@", values, lists, 1031));
        Assert.Equal("0008 @0%99999d@", AlarmTextFiller.Fill("@0%04x@ @0%99999d@", values, lists, 1031));
        Assert.Equal("@0%t#3@", AlarmTextFiller.Fill("@0%t#3@", values, lists, 1031)); // a list in itself ends
        Assert.Equal("@0%t#2K@", AlarmTextFiller.Fill("@0%t#2K@", values, null, 1031));
    }

    /// <summary>As Python's % operator.</summary>
    [Fact]
    public void FormatsAsPython() {
        foreach ((string? expected, string format, object value) in new (string?, string, object)[] {
                ("2.5", "%s", 2.5), ("1e+16", "%s", 1e16), ("1234567.0", "%s", 1234567.0), ("1.5e+300", "%s", 1.5e300), ("0.1", "%r", 0.1),
                ("0.00012", "%s", 0.00012), ("1.2e-05", "%s", 1.2e-5), ("0.0", "%s", 0.0), ("-0.0", "%s", -0.0),
                ("2", "%.0f", 2.5), ("1.50e+02", "%.2e", 150.0), ("0.0001", "%g", 1e-4), ("1e-05", "%g", 1e-5), ("1e+06", "%g", 1e6),
                ("0.000000e+00", "%e", 0.0), ("1.00e+01", "%.2e", 9.999), ("2", "%d", 2.9), ("-0005", "%05d", -5L), ("  +5", "%+4d", 5L),
                ("5   |", "%-4d|", 5L), ("0x1f", "%#x", 31L), ("-inf", "%.1f", double.NegativeInfinity), ("ab", "%.2s", "abc"),
                (null, "%d", "abc"), (null, "%d", double.NaN)}) {
            TestAssert.Equal(expected, AlarmTextFiller.Percent(format, value), format + " of " + value);
        }
    }

    /// <summary>A SINT attribute is signed.</summary>
    [Fact]
    public void SintIsSigned() {
        byte[] encoded = new ByteWriter().U8(0).U8(DataType.SINT).U8(0xfe).ToByteArray();
        Assert.Equal("-2", ObjectTree.PythonInt(Value.Decode(new ByteReader(encoded))));
    }
}
