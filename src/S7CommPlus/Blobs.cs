using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>
/// The zlib-compressed XML documents S7-1200/1500 PLCs send in EXPLORE replies (interface
/// descriptions, comments, block headers), a port of s7commplus <c>blob_decompressor</c>. Most
/// are compressed against one of 19 Siemens preset dictionaries, which the zlib header names by
/// Adler-32. The dictionaries come from thomas-v2/S7CommPlusDriver under the LGPL-3.0, so the
/// main jar does not contain them: add the <c>zlib-dicts</c> classifier artifact of this library
/// to the class path, or call <c>.LoadDictionaries(Path)</c> with a folder that holds them.
/// Without them, decompressing a stream that names a dictionary throws.
/// </summary>
internal static class Blobs {

    private static readonly Logger LOG = Logger.GetLogger(typeof(Blobs));

    /// <summary>A preset dictionary: the Adler-32 that names it, its kind (e.g. <c>"IdentES"</c>) and version.</summary>
    public sealed record Preset(long Adler, string Kind, long Version) {}

    /// <summary>A decompressed preset-dictionary stream: its dictionary, where it starts and its text.</summary>
    public sealed record PresetStream(Preset Preset, int Offset, string Text) {
        /// <summary>The text parsed as XML (no DTDs or external entities).</summary>
        public System.Xml.XmlDocument Xml() {
            return ParseXml(Text);
        }
    }

    private static readonly string[] DICTIONARY_FILES = {
        "1398a37f_CompilerSettings_90000001.xml", "1bac39f0_DebugInfo_90000001.xml", "3c55436a_LineComm_98000001.xml",
        "4b8416f0_IntfDesc_90000001.xml", "5814b03b_IdentES_98000001.xml", "66052b13_DebugInfo_IntfDesc_98000001.xml",
        "79b2bda3_LineComm_90000001.xml", "81d8db20_IdentES_90000002.xml", "845fc605_NWT_98000001.xml",
        "9b6a3a92_ExtRefData_90000001.xml", "ab6fa31e_NWC_90000001.xml", "b0155ff8_IntRefData_98000001.xml",
        "c5d26ac3_NWC_98000001.xml", "ce9b821b_IntfDescTag_90000001.xml", "da4a88f4_IntRefData_90000001.xml",
        "df91b6bb_IdentES_90000001.xml", "e2729ea1_TagLineComm_90000001.xml", "efaeae49_BodyDesc_90000001.xml",
        "fd69ac74_NWT_90000001.xml",
    };

    private static readonly Dictionary<long, Preset> PRESETS;
    private static readonly Dictionary<long, string> FILES = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, byte[]> DICTIONARIES = new();
    private static int warnedMissing;

    /// <summary>The optional assembly that embeds the LGPL-3.0 dictionaries as resources <c>zlib_dicts/NAME</c>.</summary>
    internal const string DICTIONARY_ASSEMBLY = "S7CommPlus.ZlibDictionaries";

    static Blobs() {
        Dictionary<long, Preset> presets = new();
        System.Reflection.Assembly? dictionaries = null;
        try {
            dictionaries = System.Reflection.Assembly.Load(DICTIONARY_ASSEMBLY);
        } catch (Exception e) when (e is FileNotFoundException || e is FileLoadException || e is BadImageFormatException) {
            // the dictionaries are optional
        }
        foreach (string file in DICTIONARY_FILES) {
            string stem = file.JSubstring(0, file.Length - ".xml".Length);
            int first = stem.JIndexOf('_');
            int last = stem.LastIndexOf('_');
            long adler = J.ParseLong(stem.JSubstring(0, first), 16);
            presets.Put(adler, new Preset(adler, stem.JSubstring(first + 1, last).Replace('_', ' '),
                    J.ParseLong(stem.JSubstring(last + 1), 16)));
            FILES.Put(adler, file);
            using Stream? input = dictionaries?.GetManifestResourceStream("zlib_dicts/" + file);
            if (input != null) {
                using var copy = new MemoryStream();
                input.CopyTo(copy);
                Store(adler, copy.ToArray());
            }
        }
        PRESETS = presets;
    }

    private static void Store(long adler, byte[] bytes) {
        int end = bytes.Length;
        while (end > 0 && bytes[end - 1] == '\n') {
            end--; // as s7commplus reads them: rstrip(b"\n")
        }
        DICTIONARIES[adler] = J.CopyOf(bytes, end);
    }

    /// <summary>The preset dictionaries the PLCs use, by Adler-32, whether loaded or not.</summary>
    public static IReadOnlyDictionary<long, Preset> Presets() {
        return PRESETS;
    }

    /// <summary>Whether the dictionary with this Adler-32 is loaded.</summary>
    public static bool DictionaryLoaded(long adler) {
        return DICTIONARIES.ContainsKey(adler);
    }

    /// <summary>
    /// Loads the preset dictionaries from a folder holding the S7CommPlusDriver files under their
    /// usual names (for example <c>4b8416f0_IntfDesc_90000001.xml</c>). Files whose content does not
    /// match the Adler-32 in their name are refused.
    /// </summary>
    public static int LoadDictionaries(string dir) {
        int loaded = 0;
        foreach (KeyValuePair<long, string> entry in FILES) {
            string file = System.IO.Path.Combine(dir, entry.Value);
            if (!File.Exists(file)) {
                continue;
            }
            byte[] bytes = File.ReadAllBytes(file);
            int end = bytes.Length;
            while (end > 0 && bytes[end - 1] == '\n') {
                end--;
            }
            if (Inflate.Adler32(bytes, 0, end) != entry.Key) {
                throw new InvalidDataException(J.Format("%s does not match its Adler-32 %08x", file, entry.Key));
            }
            Store(entry.Key, bytes);
            loaded++;
        }
        return loaded;
    }

    private static long U32(byte[] data, int offset) {
        return (data[offset] & 0xffL) << 24 | (data[offset + 1] & 0xffL) << 16 | (data[offset + 2] & 0xffL) << 8
                | (data[offset + 3] & 0xffL);
    }

    /// <summary>
    /// Decompresses the zlib stream at <c>offset</c>, supplying the preset dictionary its header
    /// names. As in s7commplus, a preset-dictionary stream cut short gives the text decoded so far.
    /// </summary>
    public static string Decompress(byte[] data, int offset) {
        return Decompress(data, offset, LoadedDictionary, null);
    }

    private static byte[]? LoadedDictionary(long adler) {
        return DICTIONARIES.TryGetValue(adler, out byte[]? dictionary) ? dictionary : null;
    }

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>
    /// <c>Decompress(byte[], int)</c> with the dictionaries <c>lookup</c> finds by Adler-32;
    /// <c>truncated</c>, when given, is set when a preset-dictionary stream is cut short.
    /// </summary>
    private static string Decompress(byte[] data, int offset, Func<long, byte[]?> lookup, bool[]? truncated) {
        int length = data.Length - offset;
        bool preset = length >= 6 && data[offset] == 0x78 && (data[offset + 1] & 0x20) != 0;
        byte[] output;
        try {
            if (preset) {
                long adler = U32(data, offset + 2);
                byte[]? dictionary = lookup(adler);
                if (dictionary == null) {
                    Preset? known = PRESETS.Get(adler);
                    if (known != null) {
                        throw new S7CommPlusException(J.Format("zlib preset dictionary %s (adler32=0x%08x) is not loaded: add"
                                + " the S7CommPlus.ZlibDictionaries package, or call Blobs.LoadDictionaries", known.Kind, adler));
                    }
                    throw new S7CommPlusException(J.Format("Unknown zlib preset dictionary: adler32=0x%08x", adler));
                }
                try {
                    output = Inflate.Raw(data, offset + 6, data.Length, dictionary).Output;
                } catch (Inflate.TruncatedException) {
                    if (truncated != null) {
                        truncated[0] = true;
                    }
                    return "";
                }
            } else {
                try {
                    output = Inflate.Zlib(data, offset);
                } catch (Inflate.TruncatedException) {
                    throw new S7CommPlusException("Incomplete or truncated zlib stream");
                }
            }
        } catch (Inflate.InvalidException e) {
            throw new S7CommPlusException("Invalid zlib stream: " + e.Message, e);
        }
        try {
            return StrictUtf8.GetString(output);
        } catch (ArgumentException e) {
            throw new S7CommPlusException("Decompressed text is not UTF-8", e);
        }
    }

    /// <summary>One preset-dictionary header: where it starts and its dictionary.</summary>
    public sealed record Header(int Offset, Preset Preset) {}

    /// <summary>
    /// Every preset-dictionary zlib header in <c>data</c>, in order: CMF 0x78, the FDICT flag,
    /// a valid FCHECK and a known dictionary. A match can be a coincidence inside compressed data.
    /// </summary>
    public static List<Header> PresetHeaders(byte[] data) {
        List<Header> headers = new();
        for (int i = 0; i + 6 <= data.Length; i++) {
            if ((data[i] & 0xff) != 0x78 || (data[i + 1] & 0x20) == 0
                    || ((data[i] & 0xff) << 8 | (data[i + 1] & 0xff)) % 31 != 0) {
                continue;
            }
            Preset preset = PRESETS.Get(U32(data, i + 2));
            if (preset != null) {
                headers.Add(new Header(i, preset));
            }
        }
        return headers;
    }

    /// <summary>
    /// Every preset-dictionary stream in <c>data</c> that decompresses to a non-empty text, in
    /// order (s7commplus <c>iter_preset_streams</c>).
    /// </summary>
    public static List<PresetStream> PresetStreams(byte[] data) {
        List<PresetStream> streams = new();
        foreach (Header header in PresetHeaders(data)) {
            if (!DICTIONARIES.ContainsKey(header.Preset.Adler) && Interlocked.Exchange(ref warnedMissing, 1) == 0) {
                LOG.Warning("zlib preset dictionaries are not loaded, so comments and interface descriptions are"
                        + " skipped: add the S7CommPlus.ZlibDictionaries package or call Blobs.LoadDictionaries");
            }
            string text;
            try {
                text = Decompress(data, header.Offset);
            } catch (S7CommPlusException e) {
                LOG.Fine("Skipping " + header.Preset.Kind + " stream at offset " + header.Offset + ": " + e.Message);
                continue;
            }
            if (text.Length != 0) {
                streams.Add(new PresetStream(header.Preset, header.Offset, text));
            }
        }
        return streams;
    }

    /// <summary>
    /// The first zlib stream found in <c>data</c>, decompressed, or null (s7commplus
    /// <c>find_and_decompress</c>): the first <c>78 7D</c> (a preset dictionary), else the first
    /// standard header (<c>78 01</c>, <c>78 5E</c>, <c>78 9C</c>, <c>78 DA</c>) that decodes.
    /// </summary>
    public static string? FindAndDecompress(byte[] data) {
        return FindAndDecompress(data, LoadedDictionary, null);
    }

    /// <summary>
    /// <c>.FindAndDecompress(byte[])</c> with the given preset dictionaries instead of the loaded
    /// ones, refusing (null, with <c>refused</c> set) a reply whose preset-dictionary stream is
    /// cut short: s7commplus takes the part inflated so far, which is no document (s7commplus-lean
    /// <c>ExploreXml.FindAndDecompress</c>). For the conformance oracle.
    /// </summary>
    internal static string? FindAndDecompressWith(byte[] data, List<byte[]> dictionaries, bool[] refused) {
        Func<long, byte[]?> lookup = adler => {
            foreach (byte[] dictionary in dictionaries) {
                if (Inflate.Adler32(dictionary, 0, dictionary.Length) == adler) {
                    return dictionary;
                }
            }
            return null;
        };
        return FindAndDecompress(data, lookup, refused);
    }

    private static string? FindAndDecompress(byte[] data, Func<long, byte[]?> lookup, bool[]? refused) {
        foreach (int second in new int[] {0x7d, 0x01, 0x5e, 0x9c, 0xda}) {
            for (int i = 0; i + 1 < data.Length; i++) {
                if ((data[i] & 0xff) == 0x78 && (data[i + 1] & 0xff) == second) {
                    try {
                        bool[] truncated = {false};
                        string text = Decompress(data, i, lookup, refused == null ? null : truncated);
                        if (truncated[0] && refused != null) {
                            refused[0] = true;
                            return null;
                        }
                        return text;
                    } catch (S7CommPlusException e) {
                        LOG.Fine("Decompression failed at offset " + i + ": " + e.Message);
                    }
                    break; // only the first occurrence of each magic, as in s7commplus
                }
            }
        }
        return null;
    }

    /// <summary>Parses XML with DTDs and external entities refused.</summary>
    internal static System.Xml.XmlDocument ParseXml(string text) {
        try {
            var settings = new System.Xml.XmlReaderSettings {
                DtdProcessing = System.Xml.DtdProcessing.Prohibit,
                XmlResolver = null,
            };
            var document = new System.Xml.XmlDocument { XmlResolver = null, PreserveWhitespace = true };
            using var reader = System.Xml.XmlReader.Create(new StringReader(text), settings);
            document.Load(reader);
            return document;
        } catch (System.Xml.XmlException e) {
            throw new S7CommPlusException("Not well-formed XML: " + e.Message, e);
        }
    }
}
