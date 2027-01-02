#nullable enable

namespace S7CommPlus;

// Trace jobs and block watches.
public sealed partial class S7CommPlusClient {
    /// <summary>The trace jobs in the PLC, those of TIA Portal too. Experimental.</summary>
    /// <param name="withResults">Whether to read their recordings as well.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public Task<IReadOnlyList<Trace>> GetTracesAsync(bool withResults = false, CancellationToken cancellationToken = default) {
        return RetryingAsync<IReadOnlyList<Trace>>(async token => await TracesCoreAsync(withResults, token).ConfigureAwait(false),
                cancellationToken);
    }

    private async Task<List<Trace>> TracesCoreAsync(bool withResults, CancellationToken cancellationToken) {
        return Traces.ToTraces(await ExploreObjectsAsync(Traces.JOB_CONTAINER_RID, Traces.TraceAttributes(withResults), cancellationToken)
                .ConfigureAwait(false));
    }

    /// <summary>
    /// The trace measurements saved on the PLC's memory card; none on a PLC that saves no measurements. Experimental.
    /// </summary>
    /// <param name="withResults">Whether to read their recordings as well.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public Task<IReadOnlyList<StoredTrace>> GetStoredTracesAsync(bool withResults = false, CancellationToken cancellationToken = default) {
        return RetryingAsync<IReadOnlyList<StoredTrace>>(async token => await StoredTracesCoreAsync(withResults, token).ConfigureAwait(false),
                cancellationToken);
    }

    private async Task<List<StoredTrace>> StoredTracesCoreAsync(bool withResults, CancellationToken cancellationToken) {
        return await ExploreIfFoundAsync(Traces.MEASUREMENTS_RID, Traces.MeasurementAttributes(withResults), true, cancellationToken)
                .ConfigureAwait(false) is {} found ? Traces.ToStoredTraces(found) : [];
    }

    private static async Task<List<long>> CreateObjectsAsync(Connection session, byte[] payload, int count, string operation,
            CancellationToken cancellationToken) {
        byte[] reply = await session.SendRequestAsync(Protocol.Function.CREATE_OBJECT, payload, payload.Length - 11, cancellationToken)
                .ConfigureAwait(false);
        Replies.CheckReturnValue(reply, operation);
        List<long> ids = Subscriptions.ParseCreated(reply).ObjectIds;
        return ids.Count >= count ? ids
                : throw new S7CommPlusException(Invariant($"{operation}: the PLC returned {ids.Count} of {count} object ids"));
    }

    private static async Task DeleteObjectAsync(Connection session, long id, string operation, CancellationToken cancellationToken) {
        Replies.CheckReturnValue(await session.SendRequestAsync(Protocol.Function.DELETE_OBJECT,
                Subscriptions.DeleteRequest(id, session.QualifierVersion), 4, cancellationToken).ConfigureAwait(false), operation);
    }

    /// <summary>
    /// Installs a trace job in the PLC. Experimental: it was never run on a PLC. It changes the PLC: the job uses its memory
    /// and cycle time until <see cref="DeleteTraceAsync"/>. When the trigger came, <see cref="GetTracesAsync"/> has the
    /// recording; see <see cref="Trace.IsCompleted"/>.
    /// </summary>
    /// <returns>The id of the job.</returns>
    /// <exception cref="S7CommPlusException">
    /// The PLC refused it. When only enabling the job failed, the message has its id, for the job is in the PLC.
    /// </exception>
    public Task<uint> CreateTraceAsync(TraceJob job, CancellationToken cancellationToken = default) {
        byte[] payload = Traces.TracePayload(job);
        return CheckedAsync(async token => {
            Connection session = Session();
            long id = (await CreateObjectsAsync(session, payload, 1, "Creation of the trace", token).ConfigureAwait(false))[0];
            if (job.Enabled) {
                try {
                    await EnableJobAsync(session, id, true, "Enabling the trace", token).ConfigureAwait(false);
                } catch (Exception e) when (e is S7CommPlusException or DecodeException) {
                    throw new S7CommPlusException(J.Format("%s (the trace job 0x%X is in the PLC, and was not enabled)", e.Message, id), e);
                }
            }
            return (uint) id;
        }, cancellationToken);
    }

    private static Task EnableJobAsync(Connection session, long id, bool enabled, string operation, CancellationToken cancellationToken) {
        return SetVariableAsync(session, id, Traces.JOB_ENABLED_CONFIGURED, [0, DataType.BOOL, (byte) (enabled ? 1 : 0)], operation,
                cancellationToken);
    }

    /// <summary>
    /// Has a trace job wait for its trigger, again if it already recorded, or stops it. Experimental: it was never run on a
    /// PLC.
    /// </summary>
    public Task SetTraceEnabledAsync(uint traceId, bool enabled, CancellationToken cancellationToken = default) {
        return CheckedAsync(async token => {
            await EnableJobAsync(Session(), traceId, enabled, "Enabling or disabling the trace", token).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

    /// <summary>Removes a trace job and its recording from the PLC. Experimental: it was never run on a PLC.</summary>
    /// <exception cref="S7CommPlusException">The PLC has no trace with that id; nothing was deleted.</exception>
    public Task DeleteTraceAsync(uint traceId, CancellationToken cancellationToken = default) {
        return CheckedAsync(async token => {
            if (!(await TracesCoreAsync(false, token).ConfigureAwait(false)).Exists(trace => trace.ObjectId == traceId)) {
                throw new S7CommPlusException(J.Format("The PLC has no trace 0x%X", (long) traceId));
            }
            await DeleteObjectAsync(Session(), traceId, "Deletion of the trace", token).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

    /// <summary>
    /// Deletes a trace measurement from the PLC's memory card. Experimental: it was never run on a PLC.
    /// </summary>
    /// <exception cref="S7CommPlusException">The PLC has no measurement with that id; nothing was deleted.</exception>
    public Task DeleteStoredTraceAsync(uint traceId, CancellationToken cancellationToken = default) {
        return CheckedAsync(async token => {
            if (!(await StoredTracesCoreAsync(false, token).ConfigureAwait(false)).Exists(trace => trace.ObjectId == traceId)) {
                throw new S7CommPlusException(J.Format("The PLC has no trace measurement 0x%X", (long) traceId));
            }
            await DeleteObjectAsync(Session(), traceId, "Deletion of the trace measurement", token).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

    // --- Block watches -------------------------------------------------------------------------

    private static Task AddBlockWatchCreditAsync(Connection session, SubscriptionRouter.BlockWatch watch, CancellationToken cancellationToken) {
        return SetVariableAsync(session, watch.Reference, Traces.WATCH_REFERENCE_ADD_CREDIT, [0, DataType.USINT, 1],
                "Request of a block watch report", cancellationToken);
    }

    /// <summary>
    /// Has the PLC report the values inside a running block, as TIA Portal's block editor shows them online. Experimental: it
    /// was never run on a PLC. It changes the PLC: watching takes cycle time until <see cref="DeleteBlockWatchAsync"/> or the
    /// end of the session. When the PLC refuses it, what was made before is removed again.
    /// </summary>
    /// <param name="name">Any name.</param>
    /// <param name="request">What to report, as TIA Portal sends it.</param>
    /// <param name="trigger">When to report it, as TIA Portal sends it.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The id of the watch.</returns>
    public Task<uint> CreateBlockWatchAsync(string name, byte[] request, byte[] trigger, CancellationToken cancellationToken = default) {
        return CheckedAsync(async token => {
            Connection session = SubscribingSession();
            byte[] payload = Traces.WatchPayload(session.SessionId, name, request, trigger);
            List<long> created = new();
            try {
                long job = (await CreateObjectsAsync(session, payload, 1, "Creation of the block watch", token).ConfigureAwait(false))[0];
                created.Add(job);
                List<long> ids = await CreateObjectsAsync(session, Traces.WatchSubscriptionPayload(session.SubscriptionContainerId,
                        session.SessionId, job, name), 2, "Subscription to the block watch", token).ConfigureAwait(false);
                created.Insert(0, ids[0]);
                SubscriptionRouter.BlockWatch watch = new(job, ids[1]);
                router.AddBlockWatch(session, ids[0], watch);
                await EnableJobAsync(session, job, true, "Start of the block watch", token).ConfigureAwait(false);
                await AddBlockWatchCreditAsync(session, watch, token).ConfigureAwait(false);
                return (uint) ids[0];
            } catch (Exception) {
                foreach (long id in created.Where(_ => session.Connected)) {
                    router.Remove(id);
                    try {
                        await DeleteObjectAsync(session, id, "Removal of the block watch", CancellationToken.None).ConfigureAwait(false);
                    } catch (S7CommPlusException later) {
                        LOG.Warning(later.Message);
                    }
                }
                throw;
            }
        }, cancellationToken);
    }

    /// <summary>The PLC's next report on a block watch; it asks the PLC for the one after. Experimental.</summary>
    /// <param name="watchId">The watch.</param>
    /// <param name="timeout">How long to wait, as in <see cref="ReceiveNotificationAsync(uint?, TimeSpan, CancellationToken)"/>.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="ArgumentException">The session has no such watch.</exception>
    /// <exception cref="S7CommPlusTimeoutException">None came in time.</exception>
    public async Task<BlockWatchResult> ReceiveBlockWatchResultAsync(uint watchId, TimeSpan timeout,
            CancellationToken cancellationToken = default) {
        SubscriptionRouter.BlockWatch watch = router.FindBlockWatch(watchId);
        BlockWatchResult result = await ReceiveAsync(() => router.PopBlockWatch(watchId) is byte[] frame
                ? Traces.ToWatchResult(Notification.Decode(new ByteReader(frame))) : null, timeout, cancellationToken).ConfigureAwait(false);
        return await CheckedAsync(async token => {
            await AddBlockWatchCreditAsync(Session(), watch, token).ConfigureAwait(false);
            return result;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Stops a block watch and removes it from the PLC. Experimental: it was never run on a PLC.</summary>
    /// <exception cref="ArgumentException">The session has no such watch.</exception>
    public Task DeleteBlockWatchAsync(uint watchId, CancellationToken cancellationToken = default) {
        return CheckedAsync(async token => {
            Connection session = Session();
            SubscriptionRouter.BlockWatch watch = router.FindBlockWatch(watchId);
            router.Remove(watchId);
            try {
                await DeleteObjectAsync(session, watchId, "Deletion of the subscription to the block watch", token).ConfigureAwait(false);
            } finally {
                if (session.Connected) {
                    await DeleteObjectAsync(session, watch.Job, "Deletion of the block watch", token).ConfigureAwait(false);
                }
            }
            return true;
        }, cancellationToken);
    }
}
