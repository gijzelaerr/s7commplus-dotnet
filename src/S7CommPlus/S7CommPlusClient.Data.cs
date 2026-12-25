#nullable enable

namespace S7CommPlus;

// Reads and writes by address.
public sealed partial class S7CommPlusClient {
    /// <summary>Reads bytes of a data block with standard access.</summary>
    /// <exception cref="S7CommPlusException">The PLC could not read them.</exception>
    public Task<byte[]> ReadDbAsync(int db, int start, int length, CancellationToken cancellationToken = default) {
        return RetryingAsync(async token => {
            IReadOnlyList<byte[]?> values = await ReadDbCoreAsync([new DbRange(db, start, length)], token).ConfigureAwait(false);
            return values[0] ?? throw new S7CommPlusException(Invariant(
                    $"The PLC could not read {length} bytes at offset {start} of data block {db}"));
        }, cancellationToken);
    }

    /// <summary>Reads several ranges of data blocks; the bytes of one the PLC could not read are null.</summary>
    public Task<IReadOnlyList<byte[]?>> ReadDbAsync(IReadOnlyList<DbRange> ranges, CancellationToken cancellationToken = default) {
        return RetryingAsync(token => ReadDbCoreAsync(ranges, token), cancellationToken);
    }

    private async Task<IReadOnlyList<byte[]?>> ReadDbCoreAsync(IReadOnlyList<DbRange> ranges, CancellationToken cancellationToken) {
        IReadOnlyList<byte[]?> values = await ReadItemsAsync(ranges.Select(range => Requests.RangeAddress(Requests.DbArea(range.Db),
                Protocol.Ids.DB_VALUE_ACTUAL, range.Start, range.Length)), cancellationToken).ConfigureAwait(false);
        for (int i = 0; i < values.Count; i++) {
            CheckSize(values[i], ranges[i].Length);
        }
        return values;
    }

    /// <summary>Refuses a value that is not the size that was asked for; null is a range the PLC could not read.</summary>
    internal static void CheckSize(byte[]? value, int length) {
        if (value != null && value.Length != length) {
            throw new S7CommPlusException(Invariant($"The PLC returned {value.Length} bytes for a read of {length}"));
        }
    }

    /// <summary>Writes bytes to a data block with standard access.</summary>
    /// <exception cref="S7CommPlusWriteException">The PLC refused the write.</exception>
    public Task WriteDbAsync(int db, int start, byte[] data, CancellationToken cancellationToken = default) {
        return WriteDbAsync([new DbWrite(db, start, data)], cancellationToken);
    }

    /// <summary>Writes to several ranges of data blocks, in order. A large batch takes several requests, so it is not atomic.</summary>
    /// <exception cref="S7CommPlusWriteException">The PLC refused some of them.</exception>
    /// <exception cref="S7CommPlusWriteInterruptedException">A failure left the state of some unknown.</exception>
    public Task WriteDbAsync(IReadOnlyList<DbWrite> writes, CancellationToken cancellationToken = default) {
        return WriteItemsAsync(writes.Select(write => new ItemWrite(Requests.RangeAddress(Requests.DbArea(write.Db),
                Protocol.Ids.DB_VALUE_ACTUAL, write.Start, write.Data.Length), Requests.BlobValue(write.Data))), null, cancellationToken);
    }

    /// <summary>Reads bytes of the inputs, outputs, markers, counters or timers.</summary>
    /// <exception cref="S7CommPlusException">The PLC could not read them.</exception>
    public Task<byte[]> ReadAreaAsync(PlcArea area, int start, int length, CancellationToken cancellationToken = default) {
        return RetryingAsync(async token => {
            IReadOnlyList<byte[]?> values = await ReadItemsAsync([AreaAddress(area, start, length)], token).ConfigureAwait(false);
            CheckSize(values[0], length);
            return values[0] ?? throw new S7CommPlusException(Invariant($"The PLC could not read {length} bytes at offset {start} of the {area}"));
        }, cancellationToken);
    }

    /// <summary>Writes bytes to the inputs, outputs, markers, counters or timers.</summary>
    /// <exception cref="S7CommPlusWriteException">The PLC refused the write.</exception>
    public Task WriteAreaAsync(PlcArea area, int start, byte[] data, CancellationToken cancellationToken = default) {
        return WriteItemsAsync([new ItemWrite(AreaAddress(area, start, data.Length), Requests.BlobValue(data))], null, cancellationToken);
    }

    private static Requests.Address AreaAddress(PlcArea area, int start, int length) {
        if (!Enum.IsDefined(area)) {
            throw new ArgumentException("Not an area: " + area, nameof(area));
        }
        return Requests.RangeAddress((long) area, Protocol.Ids.CONTROLLER_AREA_VALUE_ACTUAL, start, length);
    }

    /// <summary>
    /// Reads variables by their address, which is how the PLC names those of data blocks with optimized access; the bytes of
    /// one it could not read are null. <see cref="ReadTagsAsync"/> takes names instead. Experimental.
    /// </summary>
    public Task<IReadOnlyList<byte[]?>> ReadSymbolicAsync(IReadOnlyList<SymbolicItem> items, CancellationToken cancellationToken = default) {
        return RetryingAsync(token => ReadSymbolicCoreAsync(items, token), cancellationToken);
    }

    private Task<IReadOnlyList<byte[]?>> ReadSymbolicCoreAsync(IEnumerable<SymbolicItem> items, CancellationToken cancellationToken) {
        return ReadItemsAsync(items.Select(item => SymbolicAddress(item.AccessArea, item.Lids, item.SymbolCrc)), cancellationToken);
    }

    /// <summary>Writes variables by their address, in order. A large batch takes several requests, so it is not atomic. Experimental.</summary>
    /// <exception cref="S7CommPlusWriteException">The PLC refused some of them.</exception>
    /// <exception cref="S7CommPlusWriteInterruptedException">A failure left the state of some unknown.</exception>
    public Task WriteSymbolicAsync(IReadOnlyList<SymbolicWrite> writes, CancellationToken cancellationToken = default) {
        return WriteItemsAsync(writes.Select(ToItemWrite), null, cancellationToken);
    }

    private static ItemWrite ToItemWrite(SymbolicWrite write) {
        return new ItemWrite(SymbolicAddress(write.AccessArea, write.Lids, write.SymbolCrc), write.IsArray
                ? Requests.ArrayValue((int) write.DataType, write.Data) : Requests.TypedValue((int) write.DataType, write.Data));
    }

    private static Requests.Address SymbolicAddress(uint accessArea, IReadOnlyList<uint> lids, uint symbolCrc) {
        return Requests.SymbolicAddress(accessArea, lids.Select(lid => (long) lid).ToList(), symbolCrc);
    }

    private sealed record ItemWrite(Requests.Address Address, byte[] Value);

    private List<RequestPlanner.Chunk<T>> Plan<T>(Connection session, IEnumerable<T> items, Func<List<T>, byte[]> build) {
        return RequestPlanner.Plan(items.ToList(), options.MaxItemsPerRequest, options.MaxRequestBytes, session.RequestFrameOverhead, build);
    }

    private async Task<IReadOnlyList<byte[]?>> ReadItemsAsync(IEnumerable<Requests.Address> items, CancellationToken cancellationToken) {
        Connection session = Session();
        List<RequestPlanner.Chunk<Requests.Address>> chunks = Plan(session, items,
                part => Requests.ReadPayload(part, session.QualifierVersion));
        List<byte[]> replies = await session.SendRequestsAsync(Protocol.Function.GET_MULTI_VARIABLES,
                chunks.Select(chunk => chunk.Payload).ToList(), 4, options.MaxParallelRequests, cancellationToken).ConfigureAwait(false);
        List<byte[]?> values = new();
        for (int i = 0; i < chunks.Count; i++) {
            values.AddRange(Replies.ReadValues(replies[i], chunks[i].Items.Count));
        }
        return values;
    }

    /// <summary>Writes the items in as many requests as they need; <paramref name="names"/> are for the errors.</summary>
    private async Task WriteItemsAsync(IEnumerable<ItemWrite> items, IReadOnlyList<string>? names, CancellationToken cancellationToken) {
        Connection session = Session();
        List<RequestPlanner.Chunk<ItemWrite>> chunks = Plan(session, items, part => Requests.WritePayload(
                part.Select(item => item.Address).ToList(), part.Select(item => item.Value).ToList(), session.QualifierVersion));
        int total = chunks.Sum(chunk => chunk.Items.Count);
        List<S7CommPlusItemError> errors = new();
        foreach (RequestPlanner.Chunk<ItemWrite> chunk in chunks) {
            Dictionary<long, long>? refused;
            try {
                byte[] reply = await session.SendRequestAsync(Protocol.Function.SET_MULTI_VARIABLES, chunk.Payload, 4, cancellationToken)
                        .ConfigureAwait(false);
                refused = Replies.WriteErrors(reply, chunk.Items.Count);
                if (refused == null) {
                    Replies.CheckWrite(reply, chunk.Items.Count); // the PLC refused the request as a whole: raises
                    throw new S7CommPlusException("Write refused");
                }
            } catch (Exception e) when (chunk.Start > 0 && e is S7CommPlusException or OperationCanceledException) {
                throw new S7CommPlusWriteInterruptedException(errors, chunk.Start, chunk.Items.Count, total, e);
            }
            errors.AddRange(refused.OrderBy(entry => entry.Key).Select(entry => {
                int index = chunk.Start + (int) entry.Key - 1;
                return new S7CommPlusItemError(index, names?[index], (ulong) entry.Value);
            }));
        }
        if (errors.Count != 0) {
            throw new S7CommPlusWriteException(errors, total);
        }
    }
}
