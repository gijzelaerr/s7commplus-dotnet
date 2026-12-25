#nullable enable

namespace S7CommPlus;

// The CPU itself: its state, identification and clock.
public sealed partial class S7CommPlusClient {
    private static readonly TimeSpan CpuStatePollInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>Whether the CPU runs its program.</summary>
    public Task<CpuState> GetCpuStateAsync(CancellationToken cancellationToken = default) {
        return RetryingAsync(CpuStateCoreAsync, cancellationToken);
    }

    private async Task<CpuState> CpuStateCoreAsync(CancellationToken cancellationToken) {
        byte[] reply = await ExploreAsync(Protocol.Ids.NATIVE_THE_CPU_EXEC_UNIT_RID, [], cancellationToken).ConfigureAwait(false);
        Replies.CheckReturnValue(reply, "CPU state read");
        return PlcInfo.ParseCpuState(reply) switch {
            "RUN" => CpuState.Run,
            "STOP" => CpuState.Stop,
            _ => CpuState.Unknown,
        };
    }

    /// <summary>
    /// Starts the PLC program: do this only where that is safe. Returns when the PLC accepted it or, with
    /// <paramref name="waitFor"/>, when the CPU reports RUN.
    /// </summary>
    /// <param name="waitFor">How long to wait for the CPU to report the state; null for not at all.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="S7CommPlusTimeoutException">The CPU accepted it but did not report RUN in time.</exception>
    public Task StartCpuAsync(TimeSpan? waitFor = null, CancellationToken cancellationToken = default) {
        return SetCpuStateAsync(PlcInfo.RUN, CpuState.Run, waitFor, cancellationToken);
    }

    /// <summary>
    /// Stops the PLC program: do this only where that is safe. Returns when the PLC accepted it or, with
    /// <paramref name="waitFor"/>, when the CPU reports STOP.
    /// </summary>
    /// <param name="waitFor">How long to wait for the CPU to report the state; null for not at all.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="S7CommPlusTimeoutException">The CPU accepted it but did not report STOP in time.</exception>
    public Task StopCpuAsync(TimeSpan? waitFor = null, CancellationToken cancellationToken = default) {
        return SetCpuStateAsync(PlcInfo.STOP, CpuState.Stop, waitFor, cancellationToken);
    }

    private Task SetCpuStateAsync(int request, CpuState wanted, TimeSpan? waitFor, CancellationToken cancellationToken) {
        if (waitFor < TimeSpan.Zero) {
            throw new ArgumentOutOfRangeException(nameof(waitFor), waitFor, "The time to wait is negative");
        }
        return CheckedAsync(async token => {
            // A PLC that does not report its state before does not report it after either.
            bool reportsState = waitFor != null && await CpuStateCoreAsync(token).ConfigureAwait(false) != CpuState.Unknown;
            byte[] reply = await Session().SendRequestAsync(Protocol.Function.SET_VARIABLE, PlcInfo.OperatingStatePayload(request), 4, token)
                    .ConfigureAwait(false);
            Replies.CheckReturnValue(reply, "Operating-state request " + wanted);
            if (!reportsState) {
                return true;
            }
            long accepted = Environment.TickCount64;
            while (true) {
                CpuState reached = await CpuStateCoreAsync(token).ConfigureAwait(false);
                if (reached == wanted) {
                    return true;
                }
                if (Environment.TickCount64 - accepted >= waitFor!.Value.TotalMilliseconds) {
                    throw new S7CommPlusTimeoutException(Invariant($"The CPU accepted the request, but reports {reached}, not {wanted}, ")
                            + Invariant($"after {waitFor.Value.TotalSeconds:0.###} s"));
                }
                await Task.Delay(CpuStatePollInterval, token).ConfigureAwait(false);
            }
        }, cancellationToken);
    }

    /// <summary>What the CPU reports about itself: its I&amp;M records and module name.</summary>
    public Task<CpuIdentification> GetIdentificationAsync(CancellationToken cancellationToken = default) {
        return RetryingAsync(async token => {
            Connection session = Session();
            Dictionary<long, byte[]> replies = new();
            foreach ((long id, byte[] payload) in PlcInfo.IdentificationReads()) {
                replies[id] = await session.SendRequestAsync(Protocol.Function.GET_VAR_SUBSTREAMED, payload, 4, token).ConfigureAwait(false);
            }
            PlcInfo.Identification raw = PlcInfo.DecodeIdentification(replies);
            return new CpuIdentification(raw.OrderNumber, raw.SerialNumber, raw.HardwareRevision, raw.Firmware, raw.PlantDesignation,
                    raw.Location, raw.InstallationDate, raw.AdditionalInformation, raw.ModuleName);
        }, cancellationToken);
    }

    /// <summary>The clock of the PLC, in UTC.</summary>
    public Task<DateTimeOffset> GetClockAsync(CancellationToken cancellationToken = default) {
        return RetryingAsync(async token => PlcInfo.ClockFromReply(await Session().SendRequestAsync(Protocol.Function.GET_VAR_SUBSTREAMED,
                PlcInfo.ClockReadPayload(), 4, token).ConfigureAwait(false)), cancellationToken);
    }

    /// <summary>Sets the clock of the PLC.</summary>
    public Task SetClockAsync(DateTimeOffset value, CancellationToken cancellationToken = default) {
        byte[] payload = PlcInfo.ClockWritePayload(value);
        return CheckedAsync(async token => {
            Replies.CheckReturnValue(await Session().SendRequestAsync(Protocol.Function.SET_VARIABLE, payload, 4, token).ConfigureAwait(false),
                    "Write of the PLC time");
            return true;
        }, cancellationToken);
    }
}
