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

    private async Task<Dictionary<int, System.Numerics.BigInteger>> ReadVariablesAsync(Func<int, byte[]> payload, int count, string? operation,
            CancellationToken cancellationToken) {
        Connection session = Session();
        return CpuUsage.Variables(await session.SendRequestAsync(Protocol.Function.GET_MULTI_VARIABLES, payload(session.QualifierVersion), 4,
                cancellationToken).ConfigureAwait(false), count, operation);
    }

    private Task<Dictionary<int, System.Numerics.BigInteger>> ReadVariablesAsync(long target, long[] variables, string? operation,
            CancellationToken cancellationToken) {
        return ReadVariablesAsync(version => CpuUsage.VariablesPayload(target, variables, version), variables.Length, operation, cancellationToken);
    }

    /// <summary>The CPU's name in the TIA project, such as <c>PLC_1</c>; null when the PLC does not send one.</summary>
    public Task<string?> GetStationNameAsync(CancellationToken cancellationToken = default) {
        return RetryingAsync(async token => NetworkParameters.StationName(await ExploreObjectsAsync(NetworkParameters.STATION_RID,
                [NetworkParameters.STATION_NAME], token).ConfigureAwait(false)), cancellationToken);
    }

    /// <summary>The IP address, subnet mask, router and PROFINET device name of the interface X1.</summary>
    public Task<NetworkParameters> GetNetworkParametersAsync(CancellationToken cancellationToken = default) {
        return RetryingAsync(async token => NetworkParameters.Parse(await ExploreObjectsAsync(NetworkParameters.RID,
                [NetworkParameters.RECORDS], token).ConfigureAwait(false)), cancellationToken);
    }

    /// <summary>The cycle times that TIA Portal's "Online &amp; diagnostics" shows.</summary>
    public Task<CycleTime> GetCycleTimeAsync(CancellationToken cancellationToken = default) {
        return RetryingAsync(async token => CpuUsage.ToCycleTime(await ReadVariablesAsync(Protocol.Ids.NATIVE_THE_CPU_EXEC_UNIT_RID,
                CpuUsage.CYCLE_TIME_VARIABLES, "Read of the cycle time", token).ConfigureAwait(false)), cancellationToken);
    }

    /// <summary>The memories that TIA Portal's "Online &amp; diagnostics" shows.</summary>
    public Task<MemoryUsage> GetMemoryUsageAsync(CancellationToken cancellationToken = default) {
        return RetryingAsync(async token => CpuUsage.ToMemoryUsage(
                await ReadVariablesAsync(PlcInfo.NATIVE_THE_CPU_COMMON_RID, CpuUsage.MEMORY_VARIABLES, "Read of the memory usage", token)
                        .ConfigureAwait(false),
                await ReadVariablesAsync(CpuUsage.NATIVE_THE_CARD_READER_WRITER_RID, CpuUsage.MEMORY_CARD_VARIABLES, null, token)
                        .ConfigureAwait(false)), cancellationToken);
    }

    /// <summary>How many tags a request may hold and how many subscriptions the CPU has, in use and free.</summary>
    public Task<CommunicationLimits> GetCommunicationLimitsAsync(CancellationToken cancellationToken = default) {
        return RetryingAsync(async token => CpuUsage.ToLimits(await ReadVariablesAsync(CpuUsage.LimitsPayload, CpuUsage.LIMIT_VARIABLES.Length,
                "Read of the communication limits", token).ConfigureAwait(false)), cancellationToken);
    }
}
