#nullable enable

namespace S7CommPlus;

// Snapshots of data blocks.
public sealed partial class S7CommPlusClient {
    /// <summary>Keeps one load of a snapshot, which takes several requests, from mixing with another or a read of one.</summary>
    private readonly SemaphoreSlim snapshotGate = new(1, 1);

    private async Task<T> WithSnapshotGateAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken) {
        await snapshotGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try {
            return await operation(cancellationToken).ConfigureAwait(false);
        } finally {
            snapshotGate.Release();
        }
    }

    private static async Task<PValue> ReadBlockValueAsync(Connection session, int db, List<long> address, int datatype, string what,
            CancellationToken cancellationToken) {
        byte[] reply = await session.SendRequestAsync(Protocol.Function.GET_VAR_SUBSTREAMED,
                Requests.GetVarSubstreamedPayload(Requests.DbArea(db), address), 4, cancellationToken).ConfigureAwait(false);
        return DataBlockSnapshot.ValueOf(reply, datatype, Invariant($"Read of the {what} of DB{db}"));
    }

    private static async Task<(uint TypeInfoRid, ulong LayoutStamp)> ReadBlockLayoutAsync(Connection session, int db,
            CancellationToken cancellationToken) {
        PValue typeInfo = await ReadBlockValueAsync(session, db, [Protocol.Ids.DB_VALUE_ACTUAL, DataBlockSnapshot.TYPE_INFO], DataType.RID,
                "type info", cancellationToken).ConfigureAwait(false);
        PValue stamp = await ReadBlockValueAsync(session, db, [Protocol.Ids.DB_VALUE_ACTUAL, DataBlockSnapshot.LAYOUT_STAMP], DataType.ULINT,
                "layout stamp", cancellationToken).ConfigureAwait(false);
        return ((uint) typeInfo.Bits(), (ulong) stamp.Bits());
    }

    private async Task<DataBlockSnapshot> ReadBlockValuesAsync(int db, long values, CancellationToken cancellationToken) {
        Connection session = Session();
        (uint typeInfoRid, ulong layoutStamp) = await ReadBlockLayoutAsync(session, db, cancellationToken).ConfigureAwait(false);
        List<byte[]> parts = new();
        foreach ((long id, string name) in DataBlockSnapshot.PARTS) {
            parts.Add((await ReadBlockValueAsync(session, db, [values, id], DataType.BLOB, name + " values", cancellationToken)
                    .ConfigureAwait(false)).Data);
        }
        return new DataBlockSnapshot(db, typeInfoRid, layoutStamp, parts[0], parts[1], parts[2]);
    }

    /// <summary>Reads every value of a data block at once.</summary>
    public Task<DataBlockSnapshot> TakeSnapshotAsync(int db, CancellationToken cancellationToken = default) {
        Requests.DbArea(db); // checks the number
        return RetryingAsync(token => WithSnapshotGateAsync(inner => ReadBlockValuesAsync(db, Protocol.Ids.DB_VALUE_ACTUAL, inner), token),
                cancellationToken);
    }

    /// <summary>
    /// Writes the start values the PLC holds for a data block to its actual values. It overwrites every value of the block,
    /// as <see cref="LoadSnapshotAsync"/> does, and needs the same session.
    /// </summary>
    public Task ResetToStartValuesAsync(int db, CancellationToken cancellationToken = default) {
        Requests.DbArea(db); // checks the number
        return CheckedAsync(token => WithSnapshotGateAsync(async inner => {
            DataBlockSnapshot start = await ReadBlockValuesAsync(db, DataBlockSnapshot.DB_VALUE_INITIAL, inner).ConfigureAwait(false);
            return await LoadSnapshotCoreAsync(start, inner).ConfigureAwait(false);
        }, token), cancellationToken);
    }

    /// <summary>Writes a snapshot back to its data block, over every value the block holds.</summary>
    /// <remarks>
    /// It needs a session with <see cref="S7CommPlusClientOptions.SessionRole"/> 1. A CPU 1511-1 PN FW V2.9.9 and a CPU 1512SP
    /// F-1 PN FW V4.1.6 accept it so; a CPU 1211C FW V4.7 refuses it with that role too. Nothing is written when the block no
    /// longer has the layout of the snapshot, or when a part does not fit in one request of
    /// <see cref="S7CommPlusClientOptions.MaxRequestBytes"/>: loading such a block has not been captured. The parts are written
    /// one after another, so a failure can leave some of them written; the message says which.
    /// </remarks>
    /// <exception cref="ArgumentException">A part does not fit in a request; nothing was sent.</exception>
    public Task LoadSnapshotAsync(DataBlockSnapshot snapshot, CancellationToken cancellationToken = default) {
        ArgumentNullException.ThrowIfNull(snapshot);
        return CheckedAsync(token => WithSnapshotGateAsync(inner => LoadSnapshotCoreAsync(snapshot, inner), token), cancellationToken);
    }

    private static async Task SetVariableAsync(Connection session, long target, long attribute, byte[] value, string operation,
            CancellationToken cancellationToken) {
        Replies.CheckReturnValue(await session.SendRequestAsync(Protocol.Function.SET_VARIABLE,
                Requests.SetVariablePayload(target, attribute, value), 4, cancellationToken).ConfigureAwait(false), operation);
    }

    private async Task<bool> LoadSnapshotCoreAsync(DataBlockSnapshot snapshot, CancellationToken cancellationToken) {
        Connection session = Session();
        List<byte[]> payloads = LoadPayloads(snapshot, session.RequestFrameOverhead);
        // TIA Portal brackets the writes with two writes of this variable of its session: false before the first and Null
        // after the last.
        try {
            await SetVariableAsync(session, session.SessionId, DataBlockSnapshot.SESSION_COLLABORATION_TOKEN, [0, DataType.BOOL, 0],
                    "Start of loading data block values", cancellationToken).ConfigureAwait(false);
        } catch (S7CommPlusReturnValueException e) when (IsServiceResult(e, ReturnValue.SERVICE_NOT_ALLOWED)) {
            throw new S7CommPlusReturnValueException(e.Message + ". Nothing was written; loading needs a connection with session role 1, "
                    + "and a CPU 1211C FW V4.7 refuses it with that role too", e.ReturnValue);
        }
        List<string> attempted = new();
        try {
            await LoadPartsAsync(session, snapshot, payloads, attempted, cancellationToken).ConfigureAwait(false);
        } catch (Exception e) {
            try {
                if (session.Connected) {
                    await EndLoadingAsync(session, CancellationToken.None).ConfigureAwait(false);
                }
            } catch (S7CommPlusException later) {
                LOG.Warning("After a failed load of data block values: " + later.Message);
            }
            if (attempted.Count == 0 || e is OperationCanceledException) {
                throw;
            }
            throw new S7CommPlusException(Invariant($"{e.Message} (the {string.Join(" and ", attempted)} values of DB{snapshot.Number} ")
                    + "may have been written)", e);
        }
        await EndLoadingAsync(session, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private List<byte[]> LoadPayloads(DataBlockSnapshot snapshot, int overhead) {
        long area = Requests.DbArea(snapshot.Number);
        List<byte[]> payloads = new();
        foreach (((long id, string name), byte[] data) in DataBlockSnapshot.PARTS.Zip(snapshot.Parts())) {
            byte[] payload = Requests.SetVarSubstreamedPayload(area, [Protocol.Ids.DB_VALUE_ACTUAL, id], Requests.BlobValue(data));
            int size = payload.Length + overhead;
            if (options.MaxRequestBytes > 0 && size > options.MaxRequestBytes) {
                throw new ArgumentException(Invariant($"The {data.Length} bytes of {name} values of DB{snapshot.Number} need a {size}-byte ")
                        + Invariant($"request, over MaxRequestBytes ({options.MaxRequestBytes}); loading a block this large is not supported"));
            }
            payloads.Add(payload);
        }
        return payloads;
    }

    private static Task EndLoadingAsync(Connection session, CancellationToken cancellationToken) {
        return SetVariableAsync(session, session.SessionId, DataBlockSnapshot.SESSION_COLLABORATION_TOKEN, [0, DataType.NULL],
                "End of loading data block values", cancellationToken);
    }

    private static async Task LoadPartsAsync(Connection session, DataBlockSnapshot snapshot, List<byte[]> payloads, List<string> attempted,
            CancellationToken cancellationToken) {
        int db = snapshot.Number;
        bool same = await ReadBlockLayoutAsync(session, db, cancellationToken).ConfigureAwait(false)
                == (snapshot.TypeInfoRid, snapshot.LayoutStamp);
        foreach (((long id, string name), byte[] data) in DataBlockSnapshot.PARTS.Zip(snapshot.Parts())) {
            PValue size = await ReadBlockValueAsync(session, db, [Protocol.Ids.DB_VALUE_ACTUAL, id, DataBlockSnapshot.SIZE], DataType.UDINT,
                    "size of the " + name + " values", cancellationToken).ConfigureAwait(false);
            same &= size.Bits() == data.Length;
        }
        if (!same) {
            throw new S7CommPlusException(Invariant($"DB{db} in the PLC no longer has the layout of the snapshot; nothing was written"));
        }
        foreach (((_, string name), byte[] payload) in DataBlockSnapshot.PARTS.Zip(payloads)) {
            attempted.Add(name);
            Replies.CheckReturnValue(await session.SendRequestAsync(Protocol.Function.SET_VAR_SUBSTREAMED, payload, 4, cancellationToken)
                    .ConfigureAwait(false), Invariant($"Write of the {name} values of DB{db}"));
        }
    }
}
