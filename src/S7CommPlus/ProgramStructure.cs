#nullable enable

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace S7CommPlus;

/// <summary>A block or PLC data type of the program.</summary>
/// <param name="RelationId">The object's id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Number">Its number.</param>
/// <param name="BlockType"><c>OB</c>, <c>FB</c>, <c>FC</c>, <c>DB</c> or <c>UDT</c>, as the PLC sends it.</param>
/// <param name="Subtype">A finer type, such as <c>OB.ProgramCycle</c> or <c>DB.Safety</c>.</param>
/// <param name="Language">Its programming language, such as <c>SCL</c> or <c>DB</c>; empty for a data type.</param>
/// <param name="Modified">When it was last changed, in UTC, as the PLC writes it (ISO 8601 with seven decimals).</param>
/// <param name="Folder">The names of the folders it is in, the outermost first; empty outside any.</param>
public sealed record ProgramBlock(uint RelationId, string Name, long Number, string BlockType, string Subtype, string Language,
        string Modified, IReadOnlyList<string> Folder);

/// <summary>A tag table of the program.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Modified">When it was last changed, as in <see cref="ProgramBlock"/>.</param>
/// <param name="Folder">The names of the folders it is in, as in <see cref="ProgramBlock"/>.</param>
public sealed record TagTable(string Name, string Modified, IReadOnlyList<string> Folder);

/// <summary>
/// The blocks, data types and tag tables of a PLC program with the folders they are in in the TIA Portal project.
/// </summary>
/// <param name="Blocks">The blocks and data types in the order the PLC lists them.</param>
/// <param name="TagTables">The tag tables; an S7-1200 lists none.</param>
/// <param name="Xml">The document they were read from, which also has fingerprints of each block.</param>
public sealed record ProgramStructure(IReadOnlyList<ProgramBlock> Blocks, IReadOnlyList<TagTable> TagTables, string Xml) {
    // The object holds a zlib stream with an XML document, without zlib's last block and checksum; s7commplus
    // program_structure.py describes it and says on which CPUs it was seen.
    internal const long ES_INFO_RID = 0x8a11ffffL;
    internal const long CONSTANTS_GLOBAL_SYMBOLICS = 4275;
    private const int MAX_DOCUMENT = 64 << 20;
    private static readonly Regex ESCAPED = new("_x([0-9A-Fa-f]{4})_");

    /// <summary>The folders that hold something, each as the names of its path, sorted.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Folders() {
        List<IReadOnlyList<string>> found = new();
        foreach (IReadOnlyList<string> folder in Blocks.Select(block => block.Folder).Concat(TagTables.Select(table => table.Folder))) {
            if (folder.Count != 0 && !found.Exists(known => known.SequenceEqual(folder))) {
                found.Add(folder);
            }
        }
        found.Sort((a, b) => a.Zip(b, string.CompareOrdinal).FirstOrDefault(order => order != 0) is var order and not 0 ? order
                : a.Count.CompareTo(b.Count));
        return found;
    }

    /// <summary>The blocks directly in a folder, given by the names of its path; without names those in no folder.</summary>
    public IReadOnlyList<ProgramBlock> InFolder(params string[] folder) => Blocks.Where(block => block.Folder.SequenceEqual(folder)).ToList();

    private static long? Number(string text) {
        return BlockInterface.PyBigInt(text, 10) is {} value && value >= long.MinValue && value <= long.MaxValue ? (long) value : null;
    }

    internal static ProgramStructure Parse(List<Explored> roots) {
        byte[] blob = Explored.Find(roots, ES_INFO_RID).Blob(CONSTANTS_GLOBAL_SYMBOLICS)
                ?? throw new S7CommPlusException("The reply does not carry the program structure");
        string xml;
        try {
            xml = Encoding.UTF8.GetString(Inflate.OpenEnded(blob, MAX_DOCUMENT));
        } catch (Exception e) when (e is Inflate.InvalidException or Inflate.TruncatedException) {
            throw new S7CommPlusException("The program structure cannot be unpacked: " + e.Message, e);
        }
        List<XmlElement> entities = BlockInterface.Children(Blobs.ParseXml(xml).DocumentElement!, "Entity");
        XmlElement? target = entities.Find(entity => BlockInterface.Get(entity, "Id") == "Target");
        Dictionary<string, IReadOnlyList<string>> folders = target == null ? new() : FoldersOf(target);
        List<ProgramBlock> blocks = new();
        foreach (XmlElement entity in entities) {
            if (BlockInterface.Get(entity, "Id") != "Block" || BlockInterface.Find(entity, "Header") is not XmlElement header) {
                continue;
            }
            string text = BlockInterface.Get(entity, "Rid", "");
            if (Number(text) is not (long rid and >= 0 and <= 0xffffffffL)) {
                throw new S7CommPlusException("The program structure has a block with the RID \"" + text + "\"");
            }
            long number = Number(BlockInterface.Get(header, "Number", ""))
                    ?? throw new S7CommPlusException(J.Format("Block 0x%08X of the program structure has no number", rid));
            blocks.Add(new ProgramBlock((uint) rid, BlockInterface.Get(header, "Name", ""), number, BlockInterface.Get(header, "Type", ""),
                    BlockInterface.Get(header, "SubType", ""), BlockInterface.Get(header, "ProgrammingLanguage", ""),
                    BlockInterface.Get(header, "LastModified", ""), folders.GetValueOrDefault(text, [])));
        }
        List<TagTable> tables = new();
        foreach (XmlElement table in target == null ? [] : BlockInterface.Iter(target, "TagTable")) {
            string name = BlockInterface.Get(table, "Name", "");
            tables.Add(new TagTable(name, BlockInterface.Get(table, "LoadRelevantModifiedTime", ""), folders.GetValueOrDefault(name, [])));
        }
        return new ProgramStructure(blocks, tables, xml);
    }

    /// <summary>
    /// The folder of each online id. One listed twice is in the last, in the order s7commplus reads them: of the folders
    /// side by side the last one first.
    /// </summary>
    private static Dictionary<string, IReadOnlyList<string>> FoldersOf(XmlElement target) {
        Dictionary<string, IReadOnlyList<string>> folders = new();
        foreach (XmlElement unit in BlockInterface.Findall(target, "GroupStructureV2/Unit")) {
            string top = BlockInterface.Get(unit, "Name", "");
            Stack<(XmlElement Group, string[] Parent)> pending = new();
            foreach (XmlElement section in BlockInterface.Children(unit, null)) {
                foreach (XmlElement group in BlockInterface.Children(section, "Group")) {
                    pending.Push((group, top.Length == 0 ? [] : [top]));
                }
            }
            while (pending.TryPop(out (XmlElement Group, string[] Parent) next)) {
                string[] path = [.. next.Parent, BlockInterface.Get(next.Group, "Name", "")];
                foreach (XmlElement id in BlockInterface.Children(next.Group, "OnlineId")) {
                    folders[Unescape(BlockInterface.Text(id) ?? "")] = path;
                }
                foreach (XmlElement group in BlockInterface.Children(next.Group, "Group")) {
                    pending.Push((group, path));
                }
            }
        }
        return folders;
    }

    /// <summary>Undoes the <c>_xHHHH_</c> escapes of an XML name.</summary>
    internal static string Unescape(string text) {
        return ESCAPED.Replace(text, m => ((char) int.Parse(m.Groups[1].Value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture))
                .ToString());
    }
}
