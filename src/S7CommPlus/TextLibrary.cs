#nullable enable

using System.Buffers.Binary;
using System.Text;
using System.Xml;

namespace S7CommPlus;

/// <summary>
/// The text lists, project languages, configured alarm texts and alarm classes a PLC holds, from EXPLORE replies.
/// s7commplus <c>text_library.py</c> and <c>alarm.py</c> describe the layouts and say on which CPUs they were seen.
/// </summary>
internal sealed class TextLibrary {
    internal const long TEXT_CONTAINER_RID = 114;
    internal const long LANGUAGES = 2717;
    private const long OFFSETS = 608;
    private const long STRINGS = 609;

    /// <summary>Plus the LCID.</summary>
    internal const long ALARM_TEXTS_BASE = 0x8a360000L;

    /// <summary>Plus the LCID, or 0 for the texts of no language.</summary>
    internal const long TEXT_LISTS_BASE = 0x8a370000L;
    private const long LANGUAGE_TEXTS_BASE = 0x8a380000L;
    internal const long SYSTEM_DIAGNOSTICS_RID = 0x8a7e0000L;
    internal const long TEXT_LIST_NAMES = 3613;
    internal const long BLOCK_ALARM_DESCRIPTION = 7853;

    private const int VERSION = 2;
    private const int HEADER_SIZE = 16;
    private const int LAST_ADDITIONAL_TEXT = 10;

    private readonly List<byte[]> tables = [];
    private readonly byte[] texts;

    /// <summary>
    /// How many bytes of each table indexes may still use. Indexes that do not overlap fit in their table, so a reply
    /// cannot ask for more work.
    /// </summary>
    private readonly int[] left;

    private TextLibrary(Explored library, int tableCount) {
        if (library.Attributes.GetValueOrDefault(OFFSETS) is Value.BlobArray array) {
            tables.AddRange(array.Values.Select(table => table.Data));
        }
        texts = library.Blob(STRINGS) ?? [];
        if (tables.Count != tableCount || library.Blob(STRINGS) == null) {
            throw new S7CommPlusException(J.Format("Text library 0x%08X has no %d index tables and texts", library.RelationId, tableCount));
        }
        if (!tables.TrueForAll(table => Sized(table, 12))) {
            throw new S7CommPlusException(J.Format("Text library 0x%08X has an unknown index table", library.RelationId));
        }
        if (!Sized(texts, 4)) {
            throw new S7CommPlusException(J.Format("Text library 0x%08X has unknown texts", library.RelationId));
        }
        left = tables.Select(table => table.Length).ToArray();
    }

    private static long LittleEndian(byte[] data, long offset, int size) {
        long value = 0;
        for (int i = size - 1; i >= 0; i--) {
            value = value << 8 | data[offset + i];
        }
        return value;
    }

    private static bool Sized(byte[] data, int size) {
        return data.Length >= size + 4 && LittleEndian(data, 0, 4) == VERSION && LittleEndian(data, size, 4) == data.Length;
    }

    /// <summary>The records of the index at an offset of a table, each a key of some bytes and an offset.</summary>
    private List<(long Key, long Offset)> Records(int table, long offset, int keySize) {
        byte[] data = tables[table];
        if (offset + 4 > data.Length) {
            throw new S7CommPlusException("Text library table of " + data.Length + " bytes has no index at " + offset);
        }
        long count = LittleEndian(data, offset, 4);
        long size = count * (keySize + 4);
        if (size > data.Length - offset - 4 || 4 + size > left[table]) {
            throw new S7CommPlusException("Text library index of " + count + " records does not fit in its table of " + data.Length + " bytes");
        }
        left[table] -= (int) (4 + size);
        List<(long, long)> output = new();
        for (long at = offset + 4; at < offset + 4 + size; at += keySize + 4) {
            output.Add((LittleEndian(data, at, keySize), LittleEndian(data, at + keySize, 4)));
        }
        return output;
    }

    private string Text(long offset) {
        long start = offset + 2;
        if (start <= texts.Length) {
            long length = LittleEndian(texts, offset, 2);
            if (start + length <= texts.Length) {
                return Encoding.UTF8.GetString(texts, (int) start, (int) length);
            }
        }
        throw new S7CommPlusException("The text at " + offset + " does not fit in the text library of " + texts.Length + " bytes");
    }

    internal static List<TextList> TextLists(List<Explored> roots, int language) {
        TextLibrary library = new(Explored.Find(roots, TEXT_LISTS_BASE + language), 2);
        List<TextList> output = new();
        foreach ((long number, long values) in library.Records(0, HEADER_SIZE, 2)) {
            Dictionary<int, string> texts = new();
            foreach ((long value, long text) in library.Records(1, values, 2)) {
                texts[(int) value] = library.Text(text);
            }
            output.Add(new TextList((int) number, language, texts));
        }
        return output;
    }

    internal static List<ConfiguredAlarm> AlarmTexts(List<Explored> roots, int language) {
        TextLibrary library = new(Explored.Find(roots, ALARM_TEXTS_BASE + language), 3);
        Dictionary<ulong, ConfiguredAlarm> output = new();
        foreach ((long block, long alarms) in library.Records(0, HEADER_SIZE, 4)) {
            foreach ((long alarm, long kinds) in library.Records(1, alarms, 2)) {
                string[] texts = Enumerable.Repeat("", LAST_ADDITIONAL_TEXT + 1).ToArray();
                foreach ((long kind, long text) in library.Records(2, kinds, 1)) {
                    if (kind <= LAST_ADDITIONAL_TEXT) { // 255 is no text but a number of unknown meaning
                        texts[kind] = library.Text(text);
                    }
                }
                ulong id = (ulong) block << 32 | (ulong) alarm << 16;
                output[id] = new ConfiguredAlarm(id, language, new AlarmTexts(texts[1], texts[0], texts[2..]));
            }
        }
        return output.Values.ToList();
    }

    internal static List<int> Languages(List<Explored> roots) {
        Explored container = Explored.Find(roots, TEXT_CONTAINER_RID);
        List<long> found = new();
        if (container.Attributes.GetValueOrDefault(LANGUAGES) is Value.Array array) {
            int size = DataType.ArrayElementSize(array.Datatype);
            for (int at = 0; size <= 2 && at < array.Elements.Length; at += size) {
                // an array holds its elements in a fixed width
                PValue element = PValue.DecodeBody(array.Datatype, new ByteReader(array.Elements, at, at + size));
                if (ObjectTree.PythonInt(new Value.Scalar(element)) is string number) {
                    found.Add(J.ParseLong(number));
                }
            }
        } else if (container.Unsigned(LANGUAGES) is ulong single and <= int.MaxValue) {
            found.Add((long) single);
        }
        found.AddRange(container.Children.Where(child => (child.RelationId & 0xffff0000L) == LANGUAGE_TEXTS_BASE)
                .Select(child => child.RelationId & 0xffff));
        return found.Where(language => language > 0).Distinct().Select(language => (int) language).ToList();
    }

    /// <summary>The numbers of the system diagnostics' text lists by name.</summary>
    internal static Dictionary<string, int> TextListNames(List<Explored> roots) {
        byte[] data = Explored.Find(roots, SYSTEM_DIAGNOSTICS_RID).Blob(TEXT_LIST_NAMES) ?? [];
        Dictionary<string, int> output = new();
        if (data.Length == 0) {
            return output;
        }
        if (data.Length < 4 || BinaryPrimitives.ReadUInt32BigEndian(data) * 4L > data.Length - 4) {
            throw new S7CommPlusException("The text list names do not fit in " + data.Length + " bytes");
        }
        int names = 4 + 4 * (int) BinaryPrimitives.ReadUInt32BigEndian(data);
        for (int entry = 4; entry < names; entry += 4) {
            int number = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(entry));
            int start = names + BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(entry + 2));
            int end = start >= data.Length ? -1 : System.Array.IndexOf(data, (byte) 0, start);
            if (end < 0) {
                throw new S7CommPlusException("The name of text list " + number + " has no end");
            }
            output[Encoding.UTF8.GetString(data, start, end - start)] = number;
        }
        return output;
    }

    // --- Alarm classes -------------------------------------------------------------------------

    /// <summary>An <see cref="AlarmClass"/> with its names by any LCID the PLC sent.</summary>
    internal sealed record RawAlarmClass(long Id, string Name, long? Priority, bool? Acknowledge, Dictionary<long, string> DisplayNames,
            Dictionary<long, string> ShortNames) {
        internal RawAlarmClass MergedWith(RawAlarmClass later) {
            return later with {DisplayNames = Merged(DisplayNames, later.DisplayNames), ShortNames = Merged(ShortNames, later.ShortNames)};
        }

        private static Dictionary<long, string> Merged(Dictionary<long, string> texts, Dictionary<long, string> later) {
            Dictionary<long, string> output = new(texts);
            foreach ((long language, string text) in later) {
                output[language] = text;
            }
            return output;
        }

        internal AlarmClass ToAlarmClass() => new(Id, Name, Priority, Acknowledge, ByLanguage(DisplayNames), ByLanguage(ShortNames));

        private static Dictionary<int, string> ByLanguage(Dictionary<long, string> texts) {
            return texts.Where(text => text.Key <= int.MaxValue).ToDictionary(text => (int) text.Key, text => text.Value);
        }
    }

    private static long Number(string text) {
        return BlockInterface.PyBigInt(text, 10) is {} value && value >= long.MinValue && value <= long.MaxValue ? (long) value
                : throw new S7CommPlusException("not a number: " + text);
    }

    private static Dictionary<long, string> Localized(XmlElement element, string tag) {
        Dictionary<long, string> output = new();
        foreach (XmlElement text in BlockInterface.Children(element, tag)) {
            long language = Number(BlockInterface.Get(text, "LCID", "0"));
            if (language is < 0 or > 0xffffffffL) {
                throw new S7CommPlusException(language + " is not an LCID");
            }
            output[language] = BlockInterface.Text(text) ?? "";
        }
        return output;
    }

    private static RawAlarmClass AlarmClassOf(XmlElement element) {
        string? priority = BlockInterface.Get(element, "Prio");
        string? acknowledge = BlockInterface.Get(element, "Ack");
        return new RawAlarmClass(Number(BlockInterface.Get(element, "Id", "")), BlockInterface.Get(element, "Name", ""),
                priority == null ? null : Number(priority),
                acknowledge == null ? null : acknowledge.Equals("true", StringComparison.OrdinalIgnoreCase) || acknowledge == "1",
                Localized(element, "DisplayName"), Localized(element, "ShortName"));
    }

    /// <summary>
    /// The alarm classes by id: the two every TIA project has, and those of the blocks' attribute 7853, a sparse array of
    /// XML documents of which one is an AlarmClassList. Of a class listed twice the last one counts, with the names of
    /// both.
    /// </summary>
    internal static List<RawAlarmClass> AlarmClasses(List<Explored> roots) {
        SortedDictionary<long, RawAlarmClass> output = new() {
            [33] = new RawAlarmClass(33, "Acknowledgement", 0, true, new(), new()),
            [34] = new RawAlarmClass(34, "No Acknowledgement", 0, false, new(), new()),
        };
        foreach (Explored block in Explored.Find(roots, Protocol.Ids.NATIVE_THE_PLC_PROGRAM_RID).Walk()) {
            foreach (byte[] document in block.SparseBlobs(BLOCK_ALARM_DESCRIPTION).Values) {
                if (document.AsSpan().IndexOf("<AlarmClassList"u8) < 0) {
                    continue;
                }
                try {
                    string text = Legitimation.StrictUtf8(document) ?? throw new S7CommPlusException("not UTF-8");
                    foreach (XmlElement element in BlockInterface.Children(Blobs.ParseXml(text).DocumentElement!, "AlarmClass")) {
                        RawAlarmClass read = AlarmClassOf(element);
                        output[read.Id] = output.TryGetValue(read.Id, out RawAlarmClass? known) ? known.MergedWith(read) : read;
                    }
                } catch (S7CommPlusException e) {
                    throw new S7CommPlusException(J.Format("The alarm classes of block 0x%08X are malformed: %s", block.RelationId,
                            e.Message), e);
                }
            }
        }
        return output.Values.ToList();
    }
}
