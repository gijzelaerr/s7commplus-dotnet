#nullable enable

using System.Globalization;
using System.Numerics;

namespace S7CommPlus;

/// <summary>The cycle times of the CPU. One the PLC did not send is null.</summary>
/// <param name="Current">The current or last cycle.</param>
/// <param name="Shortest">The shortest cycle measured.</param>
/// <param name="Longest">The longest cycle measured.</param>
/// <param name="Minimum">The configured minimum cycle time; zero when none is set.</param>
/// <param name="Monitoring">The configured cycle monitoring time.</param>
public sealed record CycleTime(TimeSpan? Current, TimeSpan? Shortest, TimeSpan? Longest, TimeSpan? Minimum, TimeSpan? Monitoring);

/// <summary>The size of one of the CPU's memories and how much of it is in use.</summary>
/// <param name="Total">The size in bytes.</param>
/// <param name="Used">The bytes in use.</param>
public sealed record MemoryArea(long Total, long Used) {
    /// <summary>The bytes not in use.</summary>
    public long Free => Total - Used;
}

/// <summary>How much of the CPU's memories is in use. One the PLC does not report is null.</summary>
/// <param name="Load">The load memory: the memory card of an S7-1500.</param>
/// <param name="Work">The work memory, on an S7-1500 code and data together.</param>
/// <param name="Code">The part of an S7-1500's work memory for code.</param>
/// <param name="Data">The part of an S7-1500's work memory for data.</param>
/// <param name="Retain">The retentive memory.</param>
public sealed record MemoryUsage(MemoryArea? Load, MemoryArea? Work, MemoryArea? Code, MemoryArea? Data, MemoryArea? Retain);

/// <summary>
/// What a CPU lets its clients ask for. A limit the PLC did not send is null. The subscriptions are those of all clients
/// together.
/// </summary>
/// <param name="TagsPerRead">The most tags in one read request.</param>
/// <param name="TagsPerWrite">The most tags in one write request.</param>
/// <param name="Subscriptions">The most subscriptions there may be.</param>
/// <param name="SubscriptionsFree">How many more can be made.</param>
/// <param name="SubscribedTags">The most tags in all subscriptions.</param>
/// <param name="SubscribedTagsFree">How many more can be subscribed to.</param>
/// <param name="SubscriptionMemory">The memory for subscriptions in bytes.</param>
/// <param name="SubscriptionMemoryFree">How much of it is free.</param>
public sealed record CommunicationLimits(long? TagsPerRead, long? TagsPerWrite, long? Subscriptions, long? SubscriptionsFree,
        long? SubscribedTags, long? SubscribedTagsFree, long? SubscriptionMemory, long? SubscriptionMemoryFree);

/// <summary>
/// Reads the cycle time, memory usage and limits, each with one read of several variables of one object (s7commplus
/// <c>cpu_usage.py</c> and <c>cpu_limits.py</c>, which say on which CPUs they were seen).
/// </summary>
internal static class CpuUsage {
    internal const long NATIVE_THE_CARD_READER_WRITER_RID = 51;
    private const long OBJECT_ROOT = 201;
    private const long SYSTEM_LIMITS = 1037;
    private const long FREE_ITEMS = 1081;

    // The variables in the order TIA Portal asks for them.
    internal static readonly long[] CYCLE_TIME_VARIABLES = [2171, 2172, 2173, 2174, 2175];
    internal static readonly long[] MEMORY_VARIABLES = [2343, 2344, 2416, 2417, 2418, 2419, 4554, 4555, 4556, 4557];
    internal static readonly long[] MEMORY_CARD_VARIABLES = [2116, 2117];

    /// <summary>The array and element of each field of <see cref="CommunicationLimits"/>.</summary>
    internal static readonly (long Array, long Element)[] LIMIT_VARIABLES = [(SYSTEM_LIMITS, 1000), (SYSTEM_LIMITS, 1001),
        (SYSTEM_LIMITS, 0), (FREE_ITEMS, 0), (SYSTEM_LIMITS, 1), (FREE_ITEMS, 1), (SYSTEM_LIMITS, 2), (FREE_ITEMS, 2)];

    internal static byte[] VariablesPayload(long target, IReadOnlyCollection<long> variables, int qualifierVersion) {
        ByteWriter output = new ByteWriter().U32(target).VlqU32(variables.Count).VlqU32(variables.Count);
        foreach (long variable in variables) {
            output.VlqU32(variable);
        }
        return output.Bytes(Requests.ObjectQualifier(0, qualifierVersion)).U32(0).ToByteArray();
    }

    internal static byte[] LimitsPayload(int qualifierVersion) {
        ByteWriter output = new ByteWriter().U32(0).VlqU32(LIMIT_VARIABLES.Length).VlqU32(5L * LIMIT_VARIABLES.Length);
        foreach ((long array, long element) in LIMIT_VARIABLES) {
            output.VlqU32(0).VlqU32(OBJECT_ROOT).VlqU32(2).VlqU32(array).VlqU32(element);
        }
        return output.Bytes(Requests.ObjectQualifier(0, qualifierVersion)).U32(0).ToByteArray();
    }

    /// <summary>
    /// The integers a reply holds by the index of their variable. A variable the PLC refused is left out; when it
    /// answered none and <paramref name="operation"/> is not null, the refusal is raised.
    /// </summary>
    internal static Dictionary<int, BigInteger> Variables(byte[] reply, int count, string? operation) {
        Dictionary<int, BigInteger> values = new();
        try {
            ByteReader input = new(reply);
            input.VlqU64();
            for (long item = input.VlqU32(); item != 0; item = input.VlqU32()) {
                if (item > count) {
                    throw DecodeException.Invalid("unexpected item " + item);
                }
                Value value = Value.Decode(input);
                string? number = value.Datatype is DataType.UDINT or DataType.DINT or DataType.ULINT or DataType.TIMESPAN
                        ? ObjectTree.PythonInt(value) : null;
                values[(int) item - 1] = number != null ? BigInteger.Parse(number, CultureInfo.InvariantCulture)
                        : throw DecodeException.Invalid(J.Format("variable %d has datatype 0x%02X", item, value.Datatype));
            }
        } catch (DecodeException e) {
            throw new S7CommPlusException("Malformed reply to the read of CPU variables: " + e.Message, e);
        }
        if (values.Count == 0 && operation != null) {
            Replies.CheckReturnValue(reply, operation);
        }
        return values;
    }

    private static long? Number(Dictionary<int, BigInteger> values, int index) {
        return values.TryGetValue(index, out BigInteger value) && value >= long.MinValue && value <= long.MaxValue ? (long) value : null;
    }

    /// <summary>The PLC counts nanoseconds.</summary>
    private static TimeSpan? Time(Dictionary<int, BigInteger> values, int index) {
        return Number(values, index) is long nanoseconds ? TimeSpan.FromTicks(nanoseconds / TimeSpan.NanosecondsPerTick) : null;
    }

    internal static CycleTime ToCycleTime(Dictionary<int, BigInteger> values) {
        return new CycleTime(Time(values, 4), Time(values, 3), Time(values, 2), Time(values, 1), Time(values, 0));
    }

    private static MemoryArea? Area(Dictionary<int, BigInteger> values, int size, int used) {
        // An S7-1200 answers 0 for the size of a memory it does not have.
        return Number(values, size) is long total and not 0 && Number(values, used) is long inUse ? new MemoryArea(total, inUse) : null;
    }

    internal static MemoryUsage ToMemoryUsage(Dictionary<int, BigInteger> values, Dictionary<int, BigInteger> card) {
        MemoryArea? code = Area(values, 6, 9);
        MemoryArea? onCard = code == null ? null : Area(card, 0, 1);
        return new MemoryUsage(onCard ?? Area(values, 0, 1), Area(values, 4, 5), code, Area(values, 7, 8), Area(values, 2, 3));
    }

    internal static CommunicationLimits ToLimits(Dictionary<int, BigInteger> values) {
        return new CommunicationLimits(Number(values, 0), Number(values, 1), Number(values, 2), Number(values, 3),
                Number(values, 4), Number(values, 5), Number(values, 6), Number(values, 7));
    }
}
