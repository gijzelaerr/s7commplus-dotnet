#nullable enable

using System.Collections.Immutable;

namespace S7CommPlus;

// Tags by name, and the catalog of their addresses.
public sealed partial class S7CommPlusClient {
    /// <summary>VARIABLE_TYPE_STRUCT_MODIFICATION_TIME: when a type-info object last changed.</summary>
    private const long VARIABLE_TYPE_STRUCT_MODIFICATION_TIME = 529;

    private const long AUTO_REFRESH_MIN_INTERVAL_MS = 10_000;

    /// <summary>
    /// The tags of one browse, with the data blocks and the times of their type info, by RID, that tell a later program
    /// apart.
    /// </summary>
    private sealed record Catalog(IReadOnlyList<Tag> Tags, Dictionary<string, Tag> ByName, List<string> Blocks,
            Dictionary<long, byte[]> TypeInfoTimes);

    /// <summary>Lets one task at a time browse, or check for a program change.</summary>
    private readonly SemaphoreSlim browseGate = new(1, 1);

    private readonly object catalogSync = new();
    private volatile Catalog? catalog;

    /// <summary>Counts <see cref="InvalidateTags"/>, so that a browse that ran meanwhile does not keep its result.</summary>
    private int catalogEpoch;

    /// <summary>The type info whose time the PLC does not report on its own; kept when the catalog is refreshed.</summary>
    private ImmutableHashSet<long> unansweredTypeInfo = [];

    private long? lastAutoRefreshCheck;

    /// <summary>
    /// Lists the tags of all data blocks and of the inputs, outputs, markers, counters and timers. The named reads and writes
    /// use the addresses it finds; they browse by themselves when there are none yet. Experimental.
    /// </summary>
    public Task<IReadOnlyList<Tag>> BrowseAsync(CancellationToken cancellationToken = default) {
        return RetryingAsync(async token => (await WithBrowseGateAsync(() => BrowseCoreAsync(token), token).ConfigureAwait(false)).Tags,
                cancellationToken);
    }

    /// <summary>
    /// Browses again when the PLC program changed, and returns whether it did. The PLC does not check that a known address
    /// still belongs to the tag, so call this before writing by name when someone may have loaded a new program. It
    /// compares the list of data blocks and the time each one's type last changed; a change in a nested UDT or in the PLC
    /// tag table may not show, and one can come right after the check.
    /// </summary>
    public Task<bool> RefreshTagsIfProgramChangedAsync(CancellationToken cancellationToken = default) {
        return RetryingAsync(token => WithBrowseGateAsync(async () => await RefreshIfChangedAsync(token).ConfigureAwait(false) != null,
                token), cancellationToken);
    }

    /// <summary>Forgets the known tags; the next read or write by name browses again.</summary>
    public void InvalidateTags() {
        lock (catalogSync) {
            catalogEpoch++;
            catalog = null;
            unansweredTypeInfo = [];
        }
    }

    private async Task<T> WithBrowseGateAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken) {
        await browseGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try {
            return await action().ConfigureAwait(false);
        } finally {
            browseGate.Release();
        }
    }

    /// <summary>
    /// Reads the data blocks, the type-info RID of each (its LID 1) and all type info, and keeps the tags they make up. The
    /// caller holds the browse gate.
    /// </summary>
    private async Task<Catalog> BrowseCoreAsync(CancellationToken cancellationToken) {
        int epoch;
        lock (catalogSync) {
            epoch = catalogEpoch;
        }
        List<TypeInfoTree.Node> roots = new();
        List<ProgramObjectEntry> blocks = await DataBlockEntriesAsync(cancellationToken).ConfigureAwait(false);
        List<ProgramObjectEntry> numbered = blocks.Where(block => block.Number is not (null or 0) && block.Rid != 0).ToList();
        List<long> typeInfoRids = await TypeInfoRidsAsync(numbered.Select(block => block.Rid).ToList(), cancellationToken).ConfigureAwait(false);
        foreach ((ProgramObjectEntry block, long typeInfoRid) in numbered.Zip(typeInfoRids)) {
            if (typeInfoRid != 0) { // 0: a data block in load memory only
                roots.Add(TypeInfoTree.Node.Root(block.Name, block.Rid, typeInfoRid));
            }
        }
        foreach (TypeInfoTree.ProcessArea area in TypeInfoTree.PROCESS_AREAS) {
            roots.Add(TypeInfoTree.Node.Root(area.Name, area.AccessRid, area.TypeInfoRid));
        }
        byte[] reply = await ExploreAsync(Protocol.Ids.OBJECT_OMS_TYPE_INFO_CONTAINER, [], cancellationToken)
                .ConfigureAwait(false);
        List<TypeInfoTree.PObject> typeObjects = TypeInfoTree.ExtractTypeInfoObjects(reply);
        TypeInfoTree.BuildTree(roots, typeObjects);
        List<Tag> tags = TypeInfoTree.Flatten(roots);
        Dictionary<string, Tag> byName = new();
        foreach (Tag tag in tags) {
            if (!byName.TryAdd(tag.Name, tag)) {
                throw new S7CommPlusException("Duplicate symbolic tag name: " + tag.Name);
            }
        }
        HashSet<long> rootRids = roots.Select(root => root.relationId).ToHashSet();
        Dictionary<long, byte[]> times = new();
        lock (catalogSync) {
            foreach (TypeInfoTree.PObject type in typeObjects) {
                if (rootRids.Contains(type.relationId) && !unansweredTypeInfo.Contains(type.relationId)
                        && type.attributes.TryGetValue(VARIABLE_TYPE_STRUCT_MODIFICATION_TIME, out byte[]? time)) {
                    times[type.relationId] = time;
                }
            }
            Catalog browsed = new(tags.AsReadOnly(), byName, Signature(blocks), times);
            if (epoch == catalogEpoch) {
                catalog = browsed;
            }
            return browsed;
        }
    }

    /// <summary>What identifies a list of data blocks.</summary>
    private static List<string> Signature(List<ProgramObjectEntry> blocks) {
        return blocks.Select(block => Invariant($"{block.Name}\0{block.Number ?? 0}\0{block.Rid}")).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>The type-info RID of each data block, the value of its LID 1; 0 for one that has none.</summary>
    private async Task<List<long>> TypeInfoRidsAsync(List<long> dbRids, CancellationToken cancellationToken) {
        List<long> rids = new();
        int most = options.MaxItemsPerRequest > 0 ? options.MaxItemsPerRequest : Math.Max(1, dbRids.Count);
        foreach (long[] part in dbRids.Chunk(most)) {
            IReadOnlyList<byte[]?> values = await ReadSymbolicCoreAsync(part.Select(TypeInfoItem), cancellationToken).ConfigureAwait(false);
            if (part.Length > 1 && values.All(value => value == null)) {
                // The PLC may have refused the request as a whole: ask for each data block alone.
                List<byte[]?> single = new();
                foreach (long dbRid in part) {
                    single.AddRange(await ReadSymbolicCoreAsync([TypeInfoItem(dbRid)], cancellationToken).ConfigureAwait(false));
                }
                values = single;
            }
            rids.AddRange(values.Select(raw => raw is {Length: >= 4} ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(raw) : 0L));
        }
        return rids;
    }

    private static SymbolicItem TypeInfoItem(long dbRid) {
        return new SymbolicItem((uint) dbRid, [1]);
    }

    /// <summary>The new catalog when the program changed since the last browse, else null; the caller holds the browse gate.</summary>
    private async Task<Catalog?> RefreshIfChangedAsync(CancellationToken cancellationToken) {
        Catalog? known = catalog;
        if (known == null || !Signature(await DataBlockEntriesAsync(cancellationToken).ConfigureAwait(false)).SequenceEqual(known.Blocks)) {
            LOG.Info("The PLC data-block list changed; refreshing the tag catalog");
            return await BrowseCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        foreach ((long rid, byte[] seen) in known.TypeInfoTimes) {
            byte[]? current = await TypeInfoTimeAsync(rid, cancellationToken).ConfigureAwait(false);
            if (current != null && current.AsSpan().SequenceEqual(seen)) {
                continue;
            }
            LOG.Info(J.Format("Type info 0x%x changed or no longer answers; refreshing the tag catalog", rid));
            Catalog refreshed = await BrowseCoreAsync(cancellationToken).ConfigureAwait(false);
            if (current == null && refreshed.TypeInfoTimes.TryGetValue(rid, out byte[]? time) && time.AsSpan().SequenceEqual(seen)) {
                // Unchanged, but the PLC does not report the time on its own: go by the block list for this one, rather
                // than browse on every check.
                lock (catalogSync) {
                    unansweredTypeInfo = unansweredTypeInfo.Add(rid);
                    Dictionary<long, byte[]> times = new(refreshed.TypeInfoTimes);
                    times.Remove(rid);
                    Catalog reduced = refreshed with { TypeInfoTimes = times };
                    if (catalog == refreshed) {
                        catalog = reduced;
                    }
                    return reduced;
                }
            }
            return refreshed;
        }
        return null;
    }

    /// <summary>When a type-info object last changed, or null when the PLC does not report it.</summary>
    private async Task<byte[]?> TypeInfoTimeAsync(long rid, CancellationToken cancellationToken) {
        byte[] reply = await ExploreAsync(rid, [VARIABLE_TYPE_STRUCT_MODIFICATION_TIME], cancellationToken).ConfigureAwait(false);
        return TypeInfoTree.FindObjectAttribute(reply, rid, VARIABLE_TYPE_STRUCT_MODIFICATION_TIME);
    }

    /// <summary>The known tags, and whether this call browsed them.</summary>
    private async Task<(Catalog Catalog, bool Fresh)> CatalogAsync(CancellationToken cancellationToken) {
        if (catalog is {Tags.Count: > 0} known) {
            return (known, false);
        }
        return await WithBrowseGateAsync(async () => catalog is {Tags.Count: > 0} other ? (other, false)
                : (await BrowseCoreAsync(cancellationToken).ConfigureAwait(false), true), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// With <see cref="S7CommPlusClientOptions.AutoRefreshTags"/>, a newer catalog than <paramref name="used"/> when the
    /// program changed; null when it did not, or a check ran recently.
    /// </summary>
    private async Task<Catalog?> AutoRefreshAsync(Catalog used, CancellationToken cancellationToken) {
        if (!options.AutoRefreshTags) {
            return null;
        }
        return await WithBrowseGateAsync(async () => {
            if (catalog is Catalog current && !ReferenceEquals(current, used)) {
                return current; // another call refreshed it
            }
            long now = Environment.TickCount64;
            if (lastAutoRefreshCheck is long last && now - last < AUTO_REFRESH_MIN_INTERVAL_MS) {
                LOG.Fine("Skipping the automatic program-change check; the last one ran recently");
                return null;
            }
            lastAutoRefreshCheck = now;
            return await RefreshIfChangedAsync(cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Looks up names in the catalog; one that is unknown checks for a program change, with auto-refresh. Also returns the
    /// catalog when a failed read may still check that, and null when it is current.
    /// </summary>
    private async Task<(T Found, Catalog? Used)> ResolveAsync<T>(Func<Catalog, T> find, CancellationToken cancellationToken) {
        (Catalog known, bool fresh) = await CatalogAsync(cancellationToken).ConfigureAwait(false);
        Catalog? updated;
        try {
            return (find(known), fresh ? null : known);
        } catch (S7CommPlusUnknownTagException) when (!fresh) {
            updated = await AutoRefreshAsync(known, cancellationToken).ConfigureAwait(false);
            if (updated == null) {
                throw;
            }
        }
        return (find(updated), null);
    }

    private static Tag Find(Catalog known, string name) {
        return known.ByName.TryGetValue(name, out Tag? tag) ? tag : throw new S7CommPlusUnknownTagException(name);
    }

    private static List<Tag> FindAll(Catalog known, IEnumerable<string> names) => names.Select(name => Find(known, name)).ToList();

    /// <summary>A tag by its name.</summary>
    /// <exception cref="S7CommPlusUnknownTagException">The program has no such tag.</exception>
    public Task<Tag> GetTagAsync(string name, CancellationToken cancellationToken = default) {
        return RetryingAsync(async token => (await ResolveAsync(known => Find(known, name), token).ConfigureAwait(false)).Found,
                cancellationToken);
    }

    /// <summary>The tags inside a structure, UDT, DTL or array; none when the name is that of a tag, or unknown.</summary>
    public Task<IReadOnlyList<Tag>> GetMembersAsync(string name, CancellationToken cancellationToken = default) {
        return RetryingAsync(async token => Members((await CatalogAsync(token).ConfigureAwait(false)).Catalog, name), cancellationToken);
    }

    private static IReadOnlyList<Tag> Members(Catalog known, string name) {
        return known.Tags.Where(tag => Values.IsMember(name, tag.Name)).ToList();
    }

    // --- Raw bytes -----------------------------------------------------------------------------

    /// <summary>Reads a tag by name, as its raw big-endian bytes.</summary>
    /// <exception cref="S7CommPlusUnknownTagException">The program has no such tag.</exception>
    /// <exception cref="S7CommPlusException">The PLC could not read it.</exception>
    public Task<byte[]> ReadTagAsync(string name, CancellationToken cancellationToken = default) {
        return RetryingAsync(async token => (await ReadTagsCoreAsync([name], token).ConfigureAwait(false))[0] ?? throw NotRead(name),
                cancellationToken);
    }

    /// <summary>Reads tags by name, as their raw big-endian bytes; those of one the PLC could not read are null.</summary>
    /// <exception cref="S7CommPlusUnknownTagException">The program has no such tag.</exception>
    public Task<IReadOnlyList<byte[]?>> ReadTagsAsync(IReadOnlyList<string> names, CancellationToken cancellationToken = default) {
        return RetryingAsync(token => ReadTagsCoreAsync(names, token), cancellationToken);
    }

    private async Task<IReadOnlyList<byte[]?>> ReadTagsCoreAsync(IReadOnlyList<string> names, CancellationToken cancellationToken) {
        if (names.Count == 0) {
            Session();
            return [];
        }
        return (await ReadResolvedAsync(known => FindAll(known, names), tags => tags, cancellationToken).ConfigureAwait(false)).Raws;
    }

    /// <summary>Resolves names and reads their tags, once more when one fails and the program turns out to have changed.</summary>
    private async Task<(T Found, IReadOnlyList<byte[]?> Raws)> ReadResolvedAsync<T>(Func<Catalog, T> find, Func<T, IEnumerable<Tag>> tags,
            CancellationToken cancellationToken) {
        (T found, Catalog? used) = await ResolveAsync(find, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<byte[]?> raws = await ReadAddressesAsync(tags(found), cancellationToken).ConfigureAwait(false);
        if (used != null && raws.Contains(null)
                && await AutoRefreshAsync(used, cancellationToken).ConfigureAwait(false) is Catalog updated) {
            found = find(updated);
            raws = await ReadAddressesAsync(tags(found), cancellationToken).ConfigureAwait(false);
        }
        return (found, raws);
    }

    /// <summary>Requests carry symbol CRC 0: real CPUs reject the one they report in a browse.</summary>
    private Task<IReadOnlyList<byte[]?>> ReadAddressesAsync(IEnumerable<Tag> tags, CancellationToken cancellationToken) {
        return ReadSymbolicCoreAsync(tags.Select(tag => new SymbolicItem(tag.AccessArea, tag.Lids)), cancellationToken);
    }

    private static S7CommPlusException NotRead(string name) => new("The PLC could not read " + name);

    /// <summary>
    /// Writes a tag by name, as the raw big-endian bytes that <see cref="ReadTagAsync"/> returns: a STRING is its maximum
    /// length, its length and its characters, a WSTRING the same in 16-bit words, both padded to the declared length.
    /// </summary>
    /// <exception cref="S7CommPlusUnknownTagException">The program has no such tag.</exception>
    /// <exception cref="S7CommPlusWriteException">The PLC refused the write.</exception>
    public Task WriteTagAsync(string name, byte[] data, CancellationToken cancellationToken = default) {
        return WriteTagsAsync(new Dictionary<string, byte[]> {[name] = data}, cancellationToken);
    }

    /// <summary>Writes tags by name; see <see cref="WriteTagAsync"/>. A large batch takes several requests, so it is not atomic.</summary>
    /// <exception cref="S7CommPlusUnknownTagException">The program has no such tag; nothing was written.</exception>
    /// <exception cref="S7CommPlusWriteException">The PLC refused some of them.</exception>
    /// <exception cref="S7CommPlusWriteInterruptedException">A failure left the state of some unknown.</exception>
    public Task WriteTagsAsync(IReadOnlyDictionary<string, byte[]> values, CancellationToken cancellationToken = default) {
        return CheckedAsync(async token => {
            List<string> names = values.Keys.ToList();
            List<Tag> tags = (await ResolveAsync(known => FindAll(known, names), token).ConfigureAwait(false)).Found;
            await WriteResolvedAsync(tags.Select(tag => (tag, values[tag.Name])).ToList(), token).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

    private Task WriteResolvedAsync(List<(Tag Tag, byte[] Data)> writes, CancellationToken cancellationToken) {
        List<string> unsupported = writes.Where(write => Softdatatype.Get(write.Tag.DataTypeId) is not {WriteType: >= 0})
                .Select(write => write.Tag.Name).ToList();
        if (unsupported.Count != 0) {
            throw new ArgumentException("No S7CommPlus wire data type is known for: " + string.Join(", ", unsupported));
        }
        return WriteItemsAsync(writes.Select(write => {
            Softdatatype.Entry entry = Softdatatype.Get(write.Tag.DataTypeId);
            return ToItemWrite(new SymbolicWrite(write.Tag.AccessArea, write.Tag.Lids, write.Data, (WireDataType) entry.WriteType,
                    entry.WriteArray));
        }), writes.Select(write => write.Tag.Name).ToList(), cancellationToken);
    }

    // --- .NET values ---------------------------------------------------------------------------

    /// <summary>What a name stands for: a tag, or the tags of a structure or array.</summary>
    private sealed record ValuePlan(string Name, bool IsTag, IReadOnlyList<Tag> Tags);

    private static List<ValuePlan> PlanValues(Catalog known, IEnumerable<string> names) {
        return names.Select(name => {
            if (known.ByName.TryGetValue(name, out Tag? tag)) {
                return new ValuePlan(name, true, [tag]);
            }
            IReadOnlyList<Tag> members = Members(known, name);
            return members.Count != 0 ? new ValuePlan(name, false, members) : throw new S7CommPlusUnknownTagException(name);
        }).ToList();
    }

    /// <summary>
    /// Reads a tag, structure or array by name as a .NET value: a <see cref="bool"/>, number, <see cref="string"/>,
    /// <see cref="TimeSpan"/>, <see cref="DateOnly"/>, <see cref="TimeOnly"/> or <see cref="DateTime"/>; a
    /// <c>Dictionary&lt;string, object&gt;</c> for a structure and a <c>List&lt;object&gt;</c> for an array.
    /// </summary>
    /// <exception cref="S7CommPlusUnknownTagException">The program has no such tag.</exception>
    /// <exception cref="S7CommPlusException">The PLC could not read it, or a part of it.</exception>
    public Task<object> ReadValueAsync(string name, CancellationToken cancellationToken = default) {
        return RetryingAsync(async token => (await ReadValuesCoreAsync([name], token).ConfigureAwait(false))[0], cancellationToken);
    }

    /// <summary>Reads several tags, structures or arrays in one batch; see <see cref="ReadValueAsync"/>.</summary>
    /// <exception cref="S7CommPlusUnknownTagException">The program has no such tag.</exception>
    /// <exception cref="S7CommPlusException">The PLC could not read one, or a part of it.</exception>
    public Task<IReadOnlyList<object>> ReadValuesAsync(IReadOnlyList<string> names, CancellationToken cancellationToken = default) {
        return RetryingAsync(token => ReadValuesCoreAsync(names, token), cancellationToken);
    }

    private async Task<IReadOnlyList<object>> ReadValuesCoreAsync(IReadOnlyList<string> names, CancellationToken cancellationToken) {
        (List<ValuePlan> plans, IReadOnlyList<byte[]?> raws) = await ReadResolvedAsync(known => PlanValues(known, names),
                found => found.SelectMany(plan => plan.Tags), cancellationToken).ConfigureAwait(false);
        List<object> values = new();
        int position = 0;
        foreach (ValuePlan plan in plans) {
            List<KeyValuePair<string, object>> decoded = plan.Tags.Select(tag => KeyValuePair.Create(tag.Name,
                    tag.DecodeValue(raws[position++] ?? throw NotRead(tag.Name)))).ToList();
            values.Add(plan.IsTag ? decoded[0].Value : Values.Assemble(plan.Name, decoded));
        }
        return values;
    }

    /// <summary>
    /// Writes a .NET value to a tag, structure or array by name. It takes what <see cref="ReadValueAsync"/> returns; a
    /// dictionary for a structure may leave members out, a list for an array must give every element.
    /// </summary>
    /// <exception cref="ArgumentException">The tag cannot hold the value; nothing was written.</exception>
    /// <exception cref="S7CommPlusUnknownTagException">The program has no such tag.</exception>
    /// <exception cref="S7CommPlusWriteException">The PLC refused the write.</exception>
    public Task WriteValueAsync(string name, object value, CancellationToken cancellationToken = default) {
        return WriteValuesAsync(new Dictionary<string, object> {[name] = value}, cancellationToken);
    }

    /// <summary>
    /// Writes several tags, structures or arrays; see <see cref="WriteValueAsync"/>. A large batch takes several requests, so
    /// it is not atomic.
    /// </summary>
    /// <exception cref="ArgumentException">A tag cannot hold its value; nothing was written.</exception>
    /// <exception cref="S7CommPlusUnknownTagException">The program has no such tag; nothing was written.</exception>
    /// <exception cref="S7CommPlusWriteException">The PLC refused some of them.</exception>
    /// <exception cref="S7CommPlusWriteInterruptedException">A failure left the state of some unknown.</exception>
    public Task WriteValuesAsync(IReadOnlyDictionary<string, object> values, CancellationToken cancellationToken = default) {
        return CheckedAsync(async token => {
            List<ValuePlan> plans = (await ResolveAsync(known => PlanValues(known, values.Keys), token).ConfigureAwait(false)).Found;
            await WriteResolvedAsync(EncodeValues(plans, values), token).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

    private static List<(Tag Tag, byte[] Data)> EncodeValues(List<ValuePlan> plans, IReadOnlyDictionary<string, object> values) {
        List<(Tag, byte[])> encoded = new();
        HashSet<string> written = new();
        foreach (ValuePlan plan in plans) {
            Dictionary<string, Tag> byName = plan.Tags.ToDictionary(tag => tag.Name);
            Dictionary<string, object> leaves = plan.IsTag ? new() {[plan.Name] = values[plan.Name]}
                    : Values.Split(plan.Name, values[plan.Name], byName.Keys);
            if (leaves.Count == 0) {
                throw new ArgumentException("Nothing to write for " + plan.Name);
            }
            foreach ((string name, object value) in leaves) {
                if (!written.Add(name)) {
                    throw new ArgumentException(name + " is written twice");
                }
                try {
                    encoded.Add((byName[name], byName[name].EncodeValue(value)));
                } catch (ArgumentException e) {
                    throw new ArgumentException(name + ": " + e.Message, e);
                }
            }
        }
        return encoded;
    }
}
