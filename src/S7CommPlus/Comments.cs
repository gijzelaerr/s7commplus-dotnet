using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>
/// The comments typed in TIA Portal for the variables of the PLC program, by the names
/// <see cref="S7CommPlusClient.BrowseAsync"/> returns, such as <c>Motors.speed[1]</c> or <c>IArea.Start</c>.
/// </summary>
/// <remarks>
/// As a dictionary it holds the comments that were typed for a name itself, in the first of <see cref="Languages"/> each has;
/// <see cref="Find"/> also looks at the array around an element.
/// </remarks>
// A port of s7commplus comments. Two EXPLORE attributes carry the comments, compressed against preset dictionaries: LineComm
// keys a block's comments by a colon-joined path of interface ids, which the block interface turns into member names; a
// process area answers with IntfDescTag and TagLineComm, keyed by the tag's LID. A member typed with a UDT or an FB takes that
// block's comments, and an instance DB or a DB of a UDT those of its FB or UDT.
public sealed class Comments : IReadOnlyDictionary<string, string> {
    private static readonly Logger LOG = Logger.GetLogger(typeof(Comments));
    private static readonly System.Text.RegularExpressions.Regex INDEX = new("\\[[^\\]]*\\]");

    private readonly List<string> languagesPresent;
    private readonly Dictionary<string, Dictionary<string, string>> entries = new();
    private readonly Dictionary<string, HashSet<HashSet<int>>> layouts = new();

    internal Comments(Dictionary<string, Dictionary<string, string>> resolved) {
        HashSet<string> present = new();
        foreach (Dictionary<string, string> texts in resolved.Values) {
            present.AddAll(texts.KeySet());
        }
        languagesPresent = J.ListCopyOf(present);
        Dictionary<string, int> rank = new();
        for (int i = 0; i < languagesPresent.Size(); i++) {
            rank.Put(languagesPresent.Get(i), i);
        }
        foreach (KeyValuePair<string, Dictionary<string, string>> entry in resolved.EntrySet()) {
            if (entry.GetValue().IsEmpty()) {
                continue;
            }
            List<KeyValuePair<string, string>> texts = new(entry.GetValue().EntrySet());
            texts.Sort((a, b) => rank[a.Key].CompareTo(rank[b.Key]));
            Dictionary<string, string> ordered = new();
            texts.ForEach(text => ordered.Put(text.GetKey(), text.GetValue()));
            entries.Put(entry.GetKey(), J.MapCopyOf(ordered));
        }
        foreach (string name in entries.KeySet()) {
            Split split = SplitName(name);
            HashSet<int> offsets = new();
            split.Indexes.ForEach(index => offsets.Add(index.Offset));
            layouts.ComputeIfAbsent(split.Shape, key => new(SetComparer<int>.Instance)).Add(J.SetCopyOf(offsets));
        }
    }

    /// <summary>
    /// The languages the comments are in, as tags such as <c>en-US</c>, in the order first seen; the first is the default.
    /// </summary>
    public IReadOnlyList<string> Languages => languagesPresent;

    /// <summary>The comment of each variable in the default language (the first that variable has).</summary>
    public string this[string name] => TryGetValue(name, out string? text) ? text : throw new KeyNotFoundException(name);

    /// <summary>The variable names that have a comment.</summary>
    public IEnumerable<string> Keys => entries.Keys;

    /// <summary>Each variable's comment in its first language.</summary>
    public IEnumerable<string> Values => entries.Values.Select(texts => texts.Values.First());

    /// <summary>How many variables have a comment.</summary>
    public int Count => entries.Count;

    /// <summary>Whether <paramref name="name"/> has a comment of its own.</summary>
    public bool ContainsKey(string name) => entries.ContainsKey(name);

    /// <summary>The comment of <paramref name="name"/> in its first language, without fallbacks.</summary>
    public bool TryGetValue(string name, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out string value) {
        if (entries.TryGetValue(name, out Dictionary<string, string>? texts)) {
            value = texts.Values.First();
            return true;
        }
        value = null;
        return false;
    }

    /// <inheritdoc/>
    public IEnumerator<KeyValuePair<string, string>> GetEnumerator() {
        foreach (KeyValuePair<string, Dictionary<string, string>> entry in entries) {
            yield return new KeyValuePair<string, string>(entry.Key, entry.Value.Values.First());
        }
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>The comment <see cref="Find"/> gives, in each language it has; empty when there is none.</summary>
    public IReadOnlyDictionary<string, string> GetTexts(string name) {
        Dictionary<string, string> merged = new();
        foreach (string candidate in Candidates(name)) {
            Dictionary<string, string> texts = entries.Get(candidate);
            if (texts != null) {
                foreach (var text in texts) { merged.TryAdd(text.Key, text.Value); } // the nearest name wins
            }
        }
        return merged;
    }

    /// <summary>
    /// The comment of a variable, of the array it is an element of, or of its field in every
    /// element: <c>"DB.values[3]"</c> falls back to <c>"DB.values"</c> and
    /// <c>"DB.motors[1].speed"</c> to <c>"DB.motors.speed"</c>, the innermost indexes dropped
    /// first and the fewest at a time. A structure's members do not inherit its comment. Null when there is none.
    /// </summary>
    /// <param name="name">The name of the variable.</param>
    /// <param name="language">The language, such as <c>en-US</c>; null for the first of <see cref="Languages"/> it has.</param>
    public string? Find(string name, string? language = null) {
        IReadOnlyDictionary<string, string> texts = GetTexts(name);
        if (language != null) {
            return texts.GetValueOrDefault(language);
        }
        foreach (string present in languagesPresent) {
            if (texts.TryGetValue(present, out string? text)) {
                return text;
            }
        }
        return null;
    }

    private sealed record Index(int Offset, string Text) {}

    private sealed record Split(string Shape, List<Index> Indexes) {}

    /// <summary><c>"DB.m[1].s[2,3]"</c> as <c>"DB.m.s"</c> and each index with its offset there.</summary>
    private static Split SplitName(string name) {
        StringBuilder shape = new StringBuilder();
        List<Index> indexes = new();
        int last = 0;
        foreach (System.Text.RegularExpressions.Match match in INDEX.Matches(name)) {
            shape.Append(name, last, match.Index - last);
            indexes.Add(new Index(shape.Length, match.Value));
            last = match.Index + match.Length;
        }
        shape.Append(name.JSubstring(last));
        return new Split(shape.ToString(), indexes);
    }

    /// <summary><c>name</c> and the names <c>Find</c> falls back to, in the order it tries them.</summary>
    private List<string> Candidates(string name) {
        Split split = SplitName(name);
        List<int> offsets = new();
        split.Indexes.ForEach(index => offsets.Add(index.Offset));
        List<HashSet<int>> fitting = new();
        foreach (HashSet<int> layout in layouts.GetOrDefault(split.Shape, new HashSet<HashSet<int>>())) {
            if (offsets.ContainsAll(layout)) {
                fitting.Add(layout);
            }
        }
        // the fewest dropped first, then the innermost: dropped positions counted from the last index
        Dictionary<HashSet<int>, List<int>> dropped = new(SetComparer<int>.Instance);
        foreach (HashSet<int> layout in fitting) {
            List<int> positions = new();
            for (int i = 0; i < offsets.Size(); i++) {
                if (!layout.Contains(offsets.Get(i))) {
                    positions.Add(offsets.Size() - 1 - i);
                }
            }
            J.Sort(positions);
            dropped.Put(layout, positions);
        }
        fitting.Sort((a, b) => {
            if (a.Size() != b.Size()) {
                return J.Compare(b.Size(), a.Size());
            }
            List<int> x = dropped.Get(a);
            List<int> y = dropped.Get(b);
            for (int i = 0; i < Math.Min(x.Size(), y.Size()); i++) {
                int c = J.Compare(x.Get(i), y.Get(i));
                if (c != 0) {
                    return c;
                }
            }
            return J.Compare(x.Size(), y.Size());
        });
        List<string> output = new();
        string shape = split.Shape;
        foreach (HashSet<int> layout in fitting) {
            StringBuilder candidate = new StringBuilder();
            int last = 0;
            foreach (Index index in split.Indexes) {
                if (layout.Contains(index.Offset)) {
                    candidate.Append(shape, last, index.Offset - last).Append(index.Text);
                    last = index.Offset;
                }
            }
            output.Add(candidate.Append(shape.JSubstring(last)).ToString());
        }
        return output;
    }

    // --- Collecting ----------------------------------------------------------------------------

    internal const long DATA_INTERFACE_INTERFACE_DESCRIPTION = 2544;
    internal const long DATA_INTERFACE_LINE_COMMENTS = 2546;
    internal const long FB_CLASS_RID = 2578;
    internal const long UDT_CLASS_RID = 3932;

    /// <summary>The attributes to explore with: each object's name, interface and comments.</summary>
    internal static readonly List<long> ATTRIBUTES = J.ListOf(Protocol.Ids.OBJECT_VARIABLE_TYPE_NAME,
            DATA_INTERFACE_INTERFACE_DESCRIPTION, DATA_INTERFACE_LINE_COMMENTS);

    private static readonly HashSet<long> BLOCK_CLASS_IDS = J.SetOf(Protocol.Ids.DB_CLASS_RID, FB_CLASS_RID, UDT_CLASS_RID);

    /// <summary>What one block or process area contributes: its interface and its comments by id path.</summary>
    private sealed record BlockComments(BlockInterface Iface, Dictionary<string, Dictionary<string, string>> LineComments) {
        internal static BlockComments ForBlock(List<Blobs.PresetStream> streams) {
            return new BlockComments(BlockInterface.FromStreams(streams), ParseComments(streams, "LineComm", "Path"));
        }

        internal static BlockComments ForArea(List<Blobs.PresetStream> streams) {
            List<string> texts = new();
            foreach (Blobs.PresetStream stream in streams) {
                if (stream.Preset.Kind.Equals("IntfDescTag")) {
                    texts.Add(stream.Text);
                }
            }
            return new BlockComments(BlockInterface.FromTagXml(texts), ParseComments(streams, "TagLineComm", "RefID"));
        }
    }

    private static Dictionary<string, Dictionary<string, string>> ParseComments(List<Blobs.PresetStream> streams, string kind, string key) {
        Dictionary<string, Dictionary<string, string>> comments = new();
        int skipped = 0;
        foreach (Blobs.PresetStream stream in streams) {
            if (!stream.Preset.Kind.Equals(kind)) {
                continue;
            }
            System.Xml.XmlElement root;
            try {
                root = stream.Xml().DocumentElement!;
            } catch (S7CommPlusException e) {
                throw new S7CommPlusException(kind + " document is not well-formed XML: " + e.Message, e);
            }
            skipped += AddLineComments(root, key, comments);
        }
        if (skipped > 0) {
            int count = skipped;
            LOG.Fine(() => "Skipping " + count + " comments without a " + key + " attribute");
        }
        return comments;
    }

    /// <summary>
    /// Adds the comments of one LineComm or TagLineComm document: per <c>key</c> value, its texts
    /// by language, a later text for the same language winning. Returns how many comments had no
    /// <c>key</c>.
    /// </summary>
    internal static int AddLineComments(System.Xml.XmlElement root, string key, Dictionary<string, Dictionary<string, string>> comments) {
        int skipped = 0;
        foreach (System.Xml.XmlElement comment in BlockInterface.Iter(root, "Comment")) {
            string value = BlockInterface.Get(comment, key);
            if (value == null) {
                skipped++;
                continue;
            }
            Dictionary<string, string> texts = new();
            foreach (System.Xml.XmlElement entry in BlockInterface.Iter(comment, "DictEntry")) {
                string text = BlockInterface.Text(entry);
                if (text != null) {
                    texts.Put(BlockInterface.Get(entry, "Language", ""), text);
                }
            }
            if (texts.Count != 0) {
                comments.ComputeIfAbsent(value, k => new()).PutAll(texts);
            }
        }
        return skipped;
    }

    /// <summary>
    /// Collects the names, interfaces and comments of blocks and process areas from EXPLORE replies
    /// and resolves the comments onto variable names (s7commplus <c>CommentCollector</c>). One
    /// EXPLORE of the program with <c>Comments.ATTRIBUTES</c> holds every block and area.
    /// </summary>
    internal sealed class Collector {
        private readonly HashSet<string> roots = new();
        private readonly Dictionary<string, BlockComments> blocks = new();
        private readonly Dictionary<long, BlockComments> areas = new();

        /// <summary>
        /// Adds the blocks and process areas of an EXPLORE reply, at any depth. An object whose
        /// interface or comment document is corrupt is skipped and logged.
        /// </summary>
        public void Add(byte[] reply) {
            foreach (Candidate candidate in Candidates(reply)) {
                // a version precedes each stream and a checksum follows it, so the streams are searched for
                List<Blobs.PresetStream> streams = new();
                foreach (byte[] document in candidate.Documents) {
                    streams.AddAll(Blobs.PresetStreams(document));
                }
                AddStreams(candidate, streams);
            }
        }

        /// <summary>Adds one block or process area with the documents of its streams.</summary>
        internal void AddStreams(Candidate candidate, List<Blobs.PresetStream> streams) {
            if (candidate.Root) {
                roots.Add(candidate.Name);
            }
            if (streams.IsEmpty()) {
                return;
            }
            try {
                if (candidate.Area) {
                    areas.Put(candidate.RelationId, BlockComments.ForArea(streams));
                } else {
                    blocks.Put(candidate.Name, BlockComments.ForBlock(streams));
                }
            } catch (S7CommPlusException e) {
                LOG.Warning(J.Format("Skipping the comments of object 0x%08X: %s", candidate.RelationId, e.Message));
            }
        }

        /// <summary><c>Resolve(maxComments, maxDepth)</c> with at most 1000000 comments and 64 levels.</summary>
        public Comments Resolve() {
            return Resolve(1_000_000, 64);
        }

        /// <summary>
        /// Resolves the comments of the data blocks and process areas added so far. Comments a
        /// block writes itself win over those of the UDT or FB it is typed with, language by
        /// language.
        /// </summary>
        public Comments Resolve(int maxComments, int maxDepth) {
            Resolver resolver = new Resolver(blocks, maxComments, maxDepth);
            try {
                return new Comments(resolver.Program(roots, areas));
            } catch (InsufficientExecutionStackException e) {
                throw new S7CommPlusException("Blocks typed with blocks nest too deep to resolve", e);
            }
        }
    }

    /// <summary>
    /// A block or process area of an EXPLORE reply that may hold comments: its RelationId, class,
    /// name, whether it is a process area or a data block (a root of the names), and the values of
    /// <c>.ATTRIBUTES</c> in that order, empty when absent.
    /// </summary>
    internal sealed record Candidate(long RelationId, long ClassId, string Name, bool Area, bool Root, List<byte[]> Documents) {}

    /// <summary>
    /// The blocks and process areas of an EXPLORE reply, at any depth, level by level as
    /// s7commplus walks the tree. An attribute sent twice keeps its last value.
    /// </summary>
    internal static List<Candidate> Candidates(byte[] reply) {
        LinkedList<TypeInfoTree.PObject> pending = new();
        try {
            int offset = Vlq.DecodeUInt64(reply, 0).Consumed;
            while (offset < reply.Length && (reply[offset] & 0xff) != Protocol.Element.START_OF_OBJECT) {
                offset++;
            }
            if (offset < reply.Length) {
                pending.AddAll(TypeInfoTree.ParseObjects(reply, offset));
            }
        } catch (Exception e) when (e is not S7CommPlusException) {
            throw new S7CommPlusException("EXPLORE payload is truncated or malformed: " + e.Message, e);
        } catch (InsufficientExecutionStackException e) {
            throw new S7CommPlusException("EXPLORE payload nests too deep", e);
        }
        Dictionary<long, string> areaNames = new();
        foreach (TypeInfoTree.ProcessArea area in TypeInfoTree.PROCESS_AREAS) {
            areaNames.Put(area.AccessRid, area.Name);
        }
        List<Candidate> output = new();
        while (pending.Count != 0) {
            TypeInfoTree.PObject obj = pending.First!.Value;
            pending.RemoveFirst();
            pending.AddAll(obj.objects);
            long rid = obj.relationId;
            // as Replies.programObjects decodes it (s7commplus decode_object_name)
            string name = Replies.BlockName(obj.attributes.GetOrDefault(Protocol.Ids.OBJECT_VARIABLE_TYPE_NAME, new byte[0]));
            bool area = areaNames.ContainsKey(rid);
            if (!area && !(name.Length != 0 && BLOCK_CLASS_IDS.Contains(obj.classId))) {
                continue;
            }
            bool root = obj.classId == Protocol.Ids.DB_CLASS_RID && (rid & 0xffff0000L) == Protocol.Ids.DB_ACCESS_AREA_BASE;
            List<byte[]> documents = new();
            foreach (long attribute in ATTRIBUTES) {
                documents.Add(obj.attributes.GetOrDefault(attribute, new byte[0]));
            }
            output.Add(new Candidate(rid, obj.classId, name, area, root, documents));
        }
        return output;
    }

    /// <summary>Resolves each block's comments onto its member names, within the limits.</summary>
    private sealed class Resolver {
        private readonly Dictionary<string, BlockComments> blocks;
        private readonly Dictionary<string, List<BlockInterface.Member>> types = new();
        private readonly BlockInterface.IdIndex index = new BlockInterface.IdIndex();
        private readonly int maxComments;
        private readonly int maxDepth;
        private int count;
        private readonly List<string> resolving = new();
        private readonly Dictionary<string, Dictionary<string, Dictionary<string, string>>> resolved = new();

        internal Resolver(Dictionary<string, BlockComments> blocks, int maxComments, int maxDepth) {
            this.blocks = blocks;
            blocks.ForEach((name, block) => types.Put(name, block.Iface.Members));
            this.maxComments = maxComments;
            this.maxDepth = maxDepth;
        }

        internal Dictionary<string, Dictionary<string, string>> Program(HashSet<string> roots, Dictionary<long, BlockComments> areas) {
            Dictionary<string, Dictionary<string, string>> result = new();
            foreach (string name in roots) {
                if (blocks.ContainsKey(name)) {
                    foreach (KeyValuePair<string, Dictionary<string, string>> entry in Block(name).EntrySet()) {
                        result.Put(name + "." + entry.GetKey(), entry.GetValue());
                    }
                }
            }
            Dictionary<long, string> areaNames = new();
            foreach (TypeInfoTree.ProcessArea area in TypeInfoTree.PROCESS_AREAS) {
                areaNames.Put(area.AccessRid, area.Name);
            }
            foreach (KeyValuePair<long, BlockComments> area in areas.EntrySet()) {
                foreach (KeyValuePair<string, Dictionary<string, string>> entry in Comments(area.GetValue()).EntrySet()) {
                    Merge(result, areaNames.Get(area.GetKey()) + "." + entry.GetKey(), entry.GetValue());
                }
            }
            return result;
        }

        internal void Merge(Dictionary<string, Dictionary<string, string>> comments, string namePath, Dictionary<string, string> texts) {
            if (!comments.ContainsKey(namePath)) {
                count++;
                if (count > maxComments) {
                    throw new S7CommPlusException("Comments resolve to more than " + maxComments + " names");
                }
            }
            Dictionary<string, string> merged = new(comments.GetOrDefault(namePath, new()));
            merged.PutAll(texts);
            comments.Put(namePath, merged);
        }

        internal Dictionary<string, Dictionary<string, string>> Block(string name) {
            if (!resolved.ContainsKey(name)) {
                if (resolving.Size() > maxDepth) {
                    throw new S7CommPlusException("Blocks typed with blocks nest deeper than " + maxDepth + " levels");
                }
                resolving.Add(name);
                resolved.Put(name, Comments(blocks.Get(name)));
                resolving.RemoveAt(resolving.Count - 1);
            }
            return resolved.Get(name);
        }

        internal Dictionary<string, Dictionary<string, string>> Comments(BlockComments block) {
            Dictionary<string, Dictionary<string, string>> comments = new();
            List<object[]> own = new();
            OwnMembers(block.Iface.Members, "", own);
            foreach (object[] pair in own) {
                BlockInterface.Member member = (BlockInterface.Member) pair[1];
                string typedWith = member.TypedBlock();
                // a block on the way down is typed with itself: its copy would never end
                if (typedWith != null && blocks.ContainsKey(typedWith) && !resolving.Contains(typedWith)) {
                    foreach (KeyValuePair<string, Dictionary<string, string>> entry in Block(typedWith).EntrySet()) {
                        Merge(comments, pair[0] + "." + entry.GetKey(), entry.GetValue());
                    }
                }
            }
            string source = block.Iface.Source;
            Dictionary<string, Dictionary<string, string>> inherited = source != null && source.Length != 0 && blocks.ContainsKey(source)
                    ? blocks.Get(source).LineComments : new();
            foreach (Dictionary<string, Dictionary<string, string>> lineComments in J.ListOf(inherited, block.LineComments)) {
                foreach (KeyValuePair<string, Dictionary<string, string>> entry in lineComments.EntrySet()) {
                    string namePath = BlockInterface.ResolveIdPath(block.Iface.Members, entry.GetKey(), types, index);
                    if (namePath != null && namePath.Length != 0) {
                        Merge(comments, namePath, entry.GetValue());
                    }
                }
            }
            return comments;
        }

        /// <summary>Every member a block declares itself with its name path, inline Struct fields included.</summary>
        private static void OwnMembers(List<BlockInterface.Member> members, string prefix, List<object[]> output) {
            foreach (BlockInterface.Member member in members) {
                string namePath = prefix + member.Name;
                output.Add(new object[] {namePath, member});
                if (member.TypedBlock() == null && member.ElementType().Equals("Struct")) {
                    OwnMembers(member.Fields, namePath + ".", output);
                }
            }
        }
    }
}
