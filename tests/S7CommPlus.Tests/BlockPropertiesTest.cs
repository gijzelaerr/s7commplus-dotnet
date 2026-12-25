using System.Text;
using Xunit;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;



/// <summary>
/// Block properties and zlib blobs against s7commplus: tests/S7CommPlus.Tests/Resources/block_properties.txt
/// (integration/block_property_vectors.py) holds replies captured from a CPU 1512SP F-1 PN FW
/// V1.8.4 with what s7commplus parses from them.
/// </summary>
public class BlockPropertiesTest {
    /// <summary>The "field&lt;TAB&gt;value" lines of integration/block_property_vectors.py for a result.</summary>
    internal static List<string> Lines(BlockPropertiesReply props) {
        List<string> output = new();
        // the record's components, in declaration order
        foreach (System.Reflection.ParameterInfo component in typeof(BlockPropertiesReply).GetConstructors()
                .OrderByDescending(c => c.GetParameters().Length).First().GetParameters()) {
            object value = typeof(BlockPropertiesReply).GetProperty(component.Name!)!.GetValue(props);
            string text;
            if (value == null) {
                text = "-";
            } else if (value is System.Collections.IDictionary map) {
                List<string> parts = new();
                foreach (System.Collections.DictionaryEntry entry in map) {
                    parts.Add(entry.Key + "=" + ValueText(entry.Value));
                }
                text = string.Join("|", parts);
            } else {
                text = ValueText(value);
            }
            output.Add(Snake(component.Name!) + "\t" + text);
        }
        return output;
    }

    /// <summary>A value as the vectors print it.</summary>
    private static string ValueText(object? value) {
        return value switch {
            null => "null",
            bool b => b ? "true" : "false",
            DateTimeOffset t => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", System.Globalization.CultureInfo.InvariantCulture),
            _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "",
        };
    }

    private static string Snake(string name) {
        return System.Text.RegularExpressions.Regex.Replace(name, "(?<!^)([A-Z])", "_$1").ToLowerInvariant();
    }

    [Fact]
    public void CapturedRepliesMatchPython() {
        string text = TestSupport.ReadText("block_properties.txt");
        int blocks = 0;
        foreach (string block in text.JSplit("\\r?\\n\\r?\\n")) {
            if (string.IsNullOrWhiteSpace(block)) {
                continue;
            }
            List<string> lines = J.ListOf(block.Trim().JSplit("\\r?\\n"));
            string[] head = lines.Get(0).JSplit("\t");
            BlockPropertiesReply props = BlockPropertiesReply.Parse(ByteWriter.Unhex(head[2]), J.ParseLong(head[1], 16));
            Assert.True(lines.SubList(1, lines.Size()).SequenceEqual(Lines(props)),
                    head[0] + ":\n" + string.Join("\n", lines.SubList(1, lines.Size())) + "\n---\n" + string.Join("\n", Lines(props)));
            blocks++;
        }
        Assert.Equal(5, blocks);
    }

    [Fact]
    public void TechnologyObject() {
        // The SpeedAxis of a CPU 1512SP F-1 PN FW V4.1.6: DB 333, ClassId 4600, type info 0x02040035 (lab, 2026-12-17)
        BlockPropertiesReply props = BlockPropertiesReply.Parse(ByteWriter.Unhex(
                "000000000305a18a0e014da3782800a38169001505417869735fa2"), 0x8a0e014dL);
        Assert.Equal("DB", props.BlockType);
        Assert.Equal("technology_object", BlockPropertiesReply.DatablockKind(new Dictionary<string, string>(), 0x02040035L, 333L));
        Assert.Equal("technology_object", BlockPropertiesReply.DatablockKind(
                new Dictionary<string, string> { ["type"] = "IDBofFBT", ["oftype"] = "FBT" }, 0x02040035L, 333L));
        // an F-runtime instance DB
        Assert.Equal("instance", BlockPropertiesReply.DatablockKind(new Dictionary<string, string>(), 0x02050087L, 30000L));
        ProgramObjectEntry axis = new(0x8a0e014dL, Protocol.Ids.TECHNOLOGY_OBJECT_CLASS_RID, "SpeedAxis_1", null);
        Assert.True(axis.IsDatablock());
        Assert.Equal(333L, axis.Number);
        Assert.False(new ProgramObjectEntry(0x02040035L, Protocol.Ids.TECHNOLOGY_OBJECT_CLASS_RID, "", null).IsDatablock());
    }

    [Fact]
    public void Accessors() {
        BlockPropertiesReply props = BlockPropertiesReply.Parse(ByteWriter.Unhex(
                "000000000305a18a0e000a940e2800a3816900151147545f456c656d656e746172795f4f7074a2"), 0x8a0e000aL);
        Assert.Equal("GT_Elementary_Opt", props.Name);
        Assert.Equal("DB", props.BlockType);
        Assert.Equal("unknown", props.DbKind); // neither an IdentES document nor a type-info RID
        Assert.Null(props.LastLoaded());
        Assert.Equal("DB", BlockPropertiesReply.LanguageName(5));
        Assert.Equal("language 9", BlockPropertiesReply.LanguageName(9));
        Assert.Equal("en-US", BlockPropertiesReply.LanguageTag(1033));
        Assert.Equal("1081", BlockPropertiesReply.LanguageTag(1081));
        BlockPropertiesReply loaded = new BlockPropertiesReply(null, null, null, null, null, null, null, null, 1797101775546246001L,
                new(), new(), null, null, null, null, null, null, null, null, null, null);
        Assert.Equal(DateTimeOffset.Parse("2026-12-12T18:56:15.5462460Z", System.Globalization.CultureInfo.InvariantCulture), loaded.LastLoaded());
        Assert.ThrowsAny<S7CommPlusException>(() => BlockPropertiesReply.Parse(ByteWriter.Unhex("00a18a0e000a"), 0x8a0e000aL));
        Assert.ThrowsAny<S7CommPlusException>(() => BlockPropertiesReply.Parse(ByteWriter.Unhex("00"), 0x8a0e000aL));
    }

    [Fact]
    public void BlobsDecompress() {
        // s7commplus compress_blob against LineComm 0x98000001, behind a two-byte prefix
        byte[] data = ByteWriter.Unhex("0102787d3c55436ab3c17024d41843a01c36ed608d4a76ee4587f71c9e9f6aa30f576367a30f3501"
                + "c12ab6030073952293");
        string expected = "<Comments><Comment Path=\"1\"><DictEntry Language=\"en-US\">Grüße</DictEntry></Comment></Comments>";
        Assert.Equal(expected, Blobs.Decompress(data, 2));
        List<Blobs.PresetStream> streams = Blobs.PresetStreams(data);
        Assert.Single(streams);
        Assert.Equal("LineComm", streams.Get(0).Preset.Kind);
        Assert.Equal(0x98000001L, streams.Get(0).Preset.Version);
        Assert.Equal("Comments", streams.Get(0).Xml().DocumentElement!.Name);
        Assert.Equal(expected, Blobs.FindAndDecompress(data));
        Assert.Equal("plain <x/>", Blobs.FindAndDecompress(ByteWriter.Unhex("ff789c2bc849cccc53b0a9d0b7030014450356")));
        Assert.Null(Blobs.FindAndDecompress(ByteWriter.Unhex("0001020304")));
        Assert.Equal(19, Blobs.Presets().Size());
        Assert.ThrowsAny<S7CommPlusException>(() => Blobs.Decompress(ByteWriter.Unhex("787d01020304ffff"), 0));
        Assert.ThrowsAny<S7CommPlusException>(() => Blobs.Decompress(ByteWriter.Unhex("789c2bc849cccc53b0"), 0));
        Assert.ThrowsAny<S7CommPlusException>(() => Blobs.ParseXml("<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><x>&e;</x>"));
    }

    [Fact]
    public void DictionariesLoadFromAFolder() {
        string dir = Directory.CreateTempSubdirectory("s7commplus-dicts").FullName;
        try {
            foreach (Blobs.Preset preset in Blobs.Presets().Values) {
                Assert.True(Blobs.DictionaryLoaded(preset.Adler), preset.Kind); // the S7CommPlus.ZlibDictionaries reference has them
            }
            string file = "4b8416f0_IntfDesc_90000001.xml";
            using (Stream input = System.Reflection.Assembly.Load("S7CommPlus.ZlibDictionaries").GetManifestResourceStream("zlib_dicts/" + file)!) {
                using FileStream output = File.Create(Path.Combine(dir, file));
                input.CopyTo(output);
            }
            Assert.Equal(1, Blobs.LoadDictionaries(dir));
            File.WriteAllText(Path.Combine(dir, file), "not the dictionary");
            Assert.Throws<InvalidDataException>(() => Blobs.LoadDictionaries(dir));
            Assert.Equal(0, Blobs.LoadDictionaries(Path.Combine(dir, "missing")));
        } finally {
            Directory.Delete(dir, true);
        }
    }
}
