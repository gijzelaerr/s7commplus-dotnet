#nullable enable

namespace S7CommPlus;

// The blocks of the PLC program.
public sealed partial class S7CommPlusClient {
    /// <summary>The objects of the PLC program, such as its blocks.</summary>
    public Task<IReadOnlyList<ProgramObject>> GetProgramObjectsAsync(CancellationToken cancellationToken = default) {
        return RetryingAsync(async token => ToProgramObjects(await ProgramObjectEntriesAsync(token).ConfigureAwait(false)), cancellationToken);
    }

    /// <summary>The data blocks of the PLC program, those of technology objects included.</summary>
    public Task<IReadOnlyList<ProgramObject>> GetDataBlocksAsync(CancellationToken cancellationToken = default) {
        return RetryingAsync(async token => ToProgramObjects(await DataBlockEntriesAsync(token).ConfigureAwait(false)), cancellationToken);
    }

    private static IReadOnlyList<ProgramObject> ToProgramObjects(List<ProgramObjectEntry> entries) {
        return entries.Select(entry => new ProgramObject((uint) entry.Rid, (uint) entry.ClassId, entry.Name, (int?) entry.Number,
                entry.IsDatablock()) {
            BlockType = ToBlockType(entry.BlockType),
            IsFailsafe = entry.IsFailsafe,
        }).ToList();
    }

    private async Task<List<ProgramObjectEntry>> ProgramObjectEntriesAsync(CancellationToken cancellationToken) {
        return Replies.ProgramObjects(await ExploreAsync(Protocol.Ids.NATIVE_THE_PLC_PROGRAM_RID,
                [Protocol.Ids.OBJECT_VARIABLE_TYPE_NAME, Protocol.Ids.BLOCK_BLOCK_NUMBER], cancellationToken).ConfigureAwait(false));
    }

    private async Task<List<ProgramObjectEntry>> DataBlockEntriesAsync(CancellationToken cancellationToken) {
        return (await ProgramObjectEntriesAsync(cancellationToken).ConfigureAwait(false)).Where(entry => entry.IsDatablock()).ToList();
    }

    /// <summary>The reply to an EXPLORE of an object, for the given attributes or for all when there are none.</summary>
    private Task<byte[]> ExploreAsync(long rid, List<long> attributes, CancellationToken cancellationToken) {
        return Session().SendRequestAsync(Protocol.Function.EXPLORE, Requests.ExplorePayload(rid, attributes), 5, cancellationToken);
    }

    /// <summary>
    /// The properties of a block by its name: sizes, times, title, comment and header. It is found as
    /// <see cref="FindBlockAsync(string, BlockType, CancellationToken)"/> does. Experimental: verified on the S7-1500 only.
    /// </summary>
    /// <exception cref="S7CommPlusException">The program has no such block.</exception>
    public Task<BlockProperties> GetBlockPropertiesAsync(string name, BlockType blockType = BlockType.DataBlock,
            CancellationToken cancellationToken = default) {
        string type = TypeText(blockType);
        return RetryingAsync(async token => await BlockPropertiesOfAsync(await FindBlockCoreAsync(type, name, 0, token).ConfigureAwait(false),
                token).ConfigureAwait(false), cancellationToken);
    }

    /// <summary>The properties of a block by its number; see the overload that takes a name.</summary>
    /// <exception cref="S7CommPlusException">The program has no such block.</exception>
    public Task<BlockProperties> GetBlockPropertiesAsync(int number, BlockType blockType = BlockType.DataBlock,
            CancellationToken cancellationToken = default) {
        string type = TypeText(blockType);
        CheckBlockNumber(number);
        return RetryingAsync(async token => await BlockPropertiesOfAsync(await FindBlockCoreAsync(type, null, number, token).ConfigureAwait(false),
                token).ConfigureAwait(false), cancellationToken);
    }

    /// <summary>
    /// The object id of a block by its name. A system block is also found as an FB or FC when no other block has the name.
    /// An OB is found only when it is a program-cycle, cyclic-interrupt, MC_Servo or MC_Interpolator OB.
    /// </summary>
    /// <exception cref="S7CommPlusException">The program has no such block.</exception>
    public Task<uint> FindBlockAsync(string name, BlockType blockType = BlockType.DataBlock, CancellationToken cancellationToken = default) {
        ArgumentNullException.ThrowIfNull(name);
        string type = TypeText(blockType);
        return RetryingAsync(async token => (uint) await FindBlockCoreAsync(type, name, 0, token).ConfigureAwait(false), cancellationToken);
    }

    /// <summary>
    /// The object id of a block by its number; see the overload that takes a name. That of a data block follows from the
    /// number, so the PLC is not asked whether it exists.
    /// </summary>
    /// <exception cref="S7CommPlusException">The program has no such block.</exception>
    public Task<uint> FindBlockAsync(int number, BlockType blockType = BlockType.DataBlock, CancellationToken cancellationToken = default) {
        string type = TypeText(blockType);
        CheckBlockNumber(number);
        return RetryingAsync(async token => (uint) await FindBlockCoreAsync(type, null, number, token).ConfigureAwait(false), cancellationToken);
    }

    private static void CheckBlockNumber(int number) {
        if (number is < 1 or > 0xffff) {
            throw new ArgumentOutOfRangeException(nameof(number), number, "A block number is 1 to 65535");
        }
    }

    private static string TypeText(BlockType blockType) {
        return blockType switch {
            BlockType.DataBlock => "DB",
            BlockType.FunctionBlock => "FB",
            BlockType.Function => "FC",
            BlockType.OrganizationBlock => "OB",
            BlockType.SystemFunctionBlock => "SFB",
            BlockType.SystemFunction => "SFC",
            _ => throw new ArgumentException("Not a block type: " + blockType, nameof(blockType)),
        };
    }

    private static BlockType? ToBlockType(string? type) {
        return type switch {
            "DB" => BlockType.DataBlock,
            "FB" => BlockType.FunctionBlock,
            "FC" => BlockType.Function,
            "OB" => BlockType.OrganizationBlock,
            "SFB" => BlockType.SystemFunctionBlock,
            "SFC" => BlockType.SystemFunction,
            _ => null,
        };
    }

    private async Task<long> FindBlockCoreAsync(string type, string? name, int number, CancellationToken cancellationToken) {
        return type == "DB" && name == null ? Protocol.Ids.DB_ACCESS_AREA_BASE | (long) number
                : FindBlock(await ProgramObjectEntriesAsync(cancellationToken).ConfigureAwait(false), type, name, number);
    }

    /// <summary>The RelationId of the block with a name, or with a number when the name is null.</summary>
    internal static long FindBlock(List<ProgramObjectEntry> entries, string type, string? name, int number) {
        foreach (string wanted in new[] {type, "S" + type}) {
            ProgramObjectEntry? found = entries.Find(entry => (wanted == "DB" ? entry.IsDatablock() : entry.BlockType == wanted)
                    && (name != null ? entry.Name == name : entry.BlockNumber == number));
            if (found != null) {
                return found.Rid;
            }
        }
        throw new S7CommPlusException("No " + type + (name != null ? " named " + name : Invariant($" numbered {number}")));
    }

    private async Task<BlockProperties> BlockPropertiesOfAsync(long rid, CancellationToken cancellationToken) {
        byte[] reply = await ExploreAsync(rid, BlockPropertiesReply.ATTRIBUTES, cancellationToken).ConfigureAwait(false);
        Replies.CheckReturnValue(reply, J.Format("Block properties of 0x%08X", rid));
        return ToBlockProperties(BlockPropertiesReply.Parse(reply, rid));
    }

    internal static BlockProperties ToBlockProperties(BlockPropertiesReply reply) {
        return new BlockProperties {
            Name = reply.Name,
            Number = (int?) reply.Number,
            BlockType = ToBlockType(reply.BlockType),
            Language = reply.LanguageName(),
            LoadMemory = reply.LoadMemory,
            WorkMemory = reply.WorkMemory,
            BlockModified = FromUnixNanoseconds(reply.BlockModifiedNs),
            InterfaceModified = FromUnixNanoseconds(reply.InterfaceModifiedNs),
            DataModified = FromUnixNanoseconds(reply.DataModifiedNs),
            LastLoaded = FromUnixNanoseconds(reply.LastLoadedNs),
            Title = reply.Title.AsReadOnly(),
            Comment = reply.Comment.AsReadOnly(),
            Author = reply.Author,
            Family = reply.Family,
            UserDefinedId = reply.UserDefinedId,
            Version = reply.Version,
            DbKind = reply.DbKind,
            DbTypeName = reply.DbTypeName,
            DbTypeNumber = (int?) reply.DbTypeNumber,
            IsFailsafe = reply.IsFailsafe,
        };
    }

    /// <summary>
    /// The comments typed in TIA Portal for the tags of the data blocks and process areas, by the names that
    /// <see cref="BrowseAsync"/> returns. The limits stop a program whose types nest without end. Experimental: verified on
    /// TLS sessions only. Without the dictionaries of the package S7CommPlus.ZlibDictionaries or
    /// <see cref="LoadZlibDictionaries"/> there are no comments, and the log has a warning.
    /// </summary>
    /// <param name="maxComments">The most comments to return.</param>
    /// <param name="maxDepth">How deep types may nest.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public Task<Comments> GetCommentsAsync(int maxComments = 1_000_000, int maxDepth = 64, CancellationToken cancellationToken = default) {
        return RetryingAsync(async token => {
            Comments.Collector collector = new();
            collector.Add(await ExploreAsync(Protocol.Ids.NATIVE_THE_PLC_PROGRAM_RID, Comments.ATTRIBUTES, token)
                    .ConfigureAwait(false));
            return collector.Resolve(maxComments, maxDepth);
        }, cancellationToken);
    }

    /// <summary>
    /// The first XML document in the attributes of an object, such as the interface of a block; null when it has none.
    /// Experimental.
    /// </summary>
    /// <param name="relationId">The object; see <see cref="ProgramObject.RelationId"/>.</param>
    /// <param name="attributes">The ids of the attributes to ask for; null for all.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public Task<string?> ReadObjectXmlAsync(uint relationId, IReadOnlyList<uint>? attributes = null, CancellationToken cancellationToken = default) {
        List<long> ids = (attributes ?? []).Select(id => (long) id).ToList();
        return RetryingAsync(async token => Blobs.FindAndDecompress(await ExploreAsync(relationId, ids, token).ConfigureAwait(false)),
                cancellationToken);
    }
}
