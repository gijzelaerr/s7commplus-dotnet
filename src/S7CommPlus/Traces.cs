#nullable enable

using System.Buffers.Binary;

namespace S7CommPlus;

/// <summary>
/// A trace job in a PLC: it records tags when its trigger comes, and TIA Portal's trace editor shows it. The byte strings
/// have an unpublished format and are as the PLC holds them; they are empty when it does not send them, and the other
/// properties null.
/// </summary>
/// <param name="ObjectId">
/// The object it is in the PLC, for <see cref="S7CommPlusClient.SetTraceEnabledAsync"/> and
/// <see cref="S7CommPlusClient.DeleteTraceAsync"/>.
/// </param>
/// <param name="Name">Its name.</param>
/// <param name="Enabled">Whether it waits for its trigger or records.</param>
/// <param name="Permanent">Whether it stays when the connection that made it ends.</param>
/// <param name="Created">When it was made.</param>
/// <param name="BufferSize">The bytes reserved for its samples.</param>
/// <param name="Request">What it records.</param>
/// <param name="Trigger">When it records.</param>
/// <param name="Interpretation">How to read its samples.</param>
/// <param name="ClientData">What the program that made it stored with it.</param>
/// <param name="Result">The state of the recording; empty unless it was read.</param>
/// <param name="Samples">What it recorded; empty unless it was read.</param>
public sealed record Trace(uint ObjectId, string Name, bool? Enabled, bool? Permanent, DateTimeOffset? Created, ulong? BufferSize,
        byte[] Request, byte[] Trigger, byte[] Interpretation, byte[] ClientData, byte[] Result, byte[] Samples) {
    /// <summary>Whether the trigger came and the recording ended, by the first bytes of <see cref="Result"/>.</summary>
    public bool IsCompleted => Result.Length > 18 && Result[0] == 0x0c && Result[16] != 0 && Result[17] != 0 && Result[18] != 0;
}

/// <summary>A trace measurement saved on the memory card of a PLC; its byte strings are as in <see cref="Trace"/>.</summary>
/// <param name="ObjectId">The object it is in the PLC, for <see cref="S7CommPlusClient.DeleteStoredTraceAsync"/>.</param>
/// <param name="Name">Its name.</param>
/// <param name="Activated">When its trace job was enabled.</param>
/// <param name="Saved">When it was saved.</param>
/// <param name="SequenceNumber">Its number among those of the same trace.</param>
/// <param name="BufferSize">The bytes reserved for its samples.</param>
/// <param name="Request">What it records.</param>
/// <param name="Trigger">When it records.</param>
/// <param name="Interpretation">How to read its samples.</param>
/// <param name="Result">The state of the recording; empty unless it was read.</param>
/// <param name="Samples">What it recorded; empty unless it was read.</param>
public sealed record StoredTrace(uint ObjectId, string Name, DateTimeOffset? Activated, DateTimeOffset? Saved, ulong? SequenceNumber,
        ulong? BufferSize, byte[] Request, byte[] Trigger, byte[] Interpretation, byte[] Result, byte[] Samples);

/// <summary>
/// What <see cref="S7CommPlusClient.CreateTraceAsync"/> installs. Take the request, trigger and interpretation from a trace
/// that TIA Portal made, such as one that <see cref="S7CommPlusClient.GetTracesAsync"/> returns.
/// </summary>
/// <param name="Name">Its name.</param>
/// <param name="Request">What to record.</param>
/// <param name="Trigger">When to record.</param>
/// <param name="Interpretation">How to read the samples.</param>
/// <param name="BufferSize">The bytes to reserve for the samples.</param>
public sealed record TraceJob(string Name, byte[] Request, byte[] Trigger, byte[] Interpretation, uint BufferSize) {
    /// <summary>Anything to store with the job, or null.</summary>
    public byte[]? ClientData { get; init; }

    /// <summary>Whether the job stays when this connection ends (yes).</summary>
    public bool Permanent { get; init; } = true;

    /// <summary>
    /// Whether the job waits for the trigger at once (yes), rather than after
    /// <see cref="S7CommPlusClient.SetTraceEnabledAsync"/>.
    /// </summary>
    public bool Enabled { get; init; } = true;
}

/// <summary>How often a watch point inside a block was reached.</summary>
/// <param name="Executions">How often it was reached.</param>
/// <param name="Rlo">Its result of logic operation; null when it was not reached.</param>
public sealed record WatchPoint(long Executions, bool? Rlo);

/// <summary>One report of a block watch job.</summary>
/// <param name="WatchId">The watch that <see cref="S7CommPlusClient.CreateBlockWatchAsync"/> returned.</param>
/// <param name="SequenceNumber">The number of the report.</param>
/// <param name="Enabled">Whether the job is enabled; null when the PLC did not send it.</param>
/// <param name="Data">The values, at the offsets the request gave them.</param>
public sealed record BlockWatchResult(uint WatchId, uint SequenceNumber, bool? Enabled, byte[] Data) {
    /// <summary>The watch point at an offset of the values.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The values end before it.</exception>
    public WatchPoint WatchPointAt(int offset) {
        if (offset < 0 || offset > Data.Length - 4) {
            throw new ArgumentOutOfRangeException(nameof(offset), offset, "No watch point there in " + Data.Length + " bytes");
        }
        uint word = BinaryPrimitives.ReadUInt32BigEndian(Data.AsSpan(offset));
        return new WatchPoint(word & 0x3fffffff, word == 0 ? null : word >> 31 != 0);
    }
}

/// <summary>
/// The requests and replies of trace jobs and block watch jobs, as in s7commplus <c>trace.py</c>, which has the sources;
/// only the reads of a PLC without trace jobs were tested on PLCs.
/// </summary>
internal static class Traces {
    internal const long JOB_CONTAINER_RID = 7;
    internal const long MEASUREMENTS_RID = 116;
    private const long TRACE_JOB_CLASS = 8138;
    private const long MEASUREMENT_CLASS = 8143;
    private const long WATCH_JOB_CLASS = 2709;
    private const long WATCH_REFERENCE_CLASS = 2712;
    private const long WATCH_REFERENCE_JOB = 2697;
    internal const long WATCH_REFERENCE_ADD_CREDIT = 2711;

    internal const long JOB_ENABLED_CONFIGURED = 2687;
    private const long JOB_ENABLED = 2688;
    private const long JOB_CONTINUING = 2689;
    private const long JOB_CREATED = 2690;
    private const long JOB_MODIFYING = 2691;
    private const long JOB_CREDIT = 2692;
    private const long JOB_REQUEST = 2693;
    private const long JOB_TRIGGER = 2694;
    private const long JOB_RESULT = 2695;
    private const long JOB_BUFFER_SIZE = 7647;
    private const long JOB_CLIENT_DATA = 7648;
    private const long JOB_INTERPRETATION = 8140;
    private const long JOB_SAMPLES = 8142;

    private const long MEASUREMENT_ACTIVATED = 8145;
    private const long MEASUREMENT_INTERPRETATION = 8147;
    private const long MEASUREMENT_SAMPLES = 8148;
    private const long MEASUREMENT_BUFFER_SIZE = 8149;
    private const long MEASUREMENT_SEQUENCE = 8150;
    private const long MEASUREMENT_REQUEST = 8151;
    private const long MEASUREMENT_RESULT = 8152;
    private const long MEASUREMENT_SAVED = 8153;
    private const long MEASUREMENT_TRIGGER = 8154;

    private const long WATCH_RESULT = 9;
    private const long WATCH_CREDIT = 10;
    private const long WATCH_ENABLED = 11;

    /// <summary>The relation id of a block watch's subscription.</summary>
    private const long WATCH_SUBSCRIPTION_RELATION_ID = 0x7fffc001L;

    internal static List<long> TraceAttributes(bool withResults) {
        List<long> attributes = [Protocol.Ids.OBJECT_VARIABLE_TYPE_NAME, JOB_ENABLED_CONFIGURED, JOB_ENABLED, JOB_CONTINUING, JOB_CREATED,
            JOB_REQUEST, JOB_TRIGGER, JOB_BUFFER_SIZE, JOB_CLIENT_DATA, JOB_INTERPRETATION];
        if (withResults) {
            attributes.AddRange([JOB_RESULT, JOB_SAMPLES]);
        }
        return attributes;
    }

    internal static List<long> MeasurementAttributes(bool withResults) {
        List<long> attributes = [Protocol.Ids.OBJECT_VARIABLE_TYPE_NAME, MEASUREMENT_ACTIVATED, MEASUREMENT_INTERPRETATION,
            MEASUREMENT_BUFFER_SIZE, MEASUREMENT_SEQUENCE, MEASUREMENT_REQUEST, MEASUREMENT_SAVED, MEASUREMENT_TRIGGER];
        if (withResults) {
            attributes.AddRange([MEASUREMENT_RESULT, MEASUREMENT_SAMPLES]);
        }
        return attributes;
    }

    /// <summary>A timestamp attribute in nanoseconds; null without it or for zero. As s7commplus, in whole microseconds.</summary>
    private static DateTimeOffset? Time(Explored source, long id) {
        return source.Unsigned(id) is ulong nanoseconds and not 0
                ? DateTimeOffset.UnixEpoch.AddTicks((long) (nanoseconds / 1000) * TimeSpan.TicksPerMicrosecond) : null;
    }

    internal static List<Trace> ToTraces(List<Explored> roots) {
        // The class of a trace job is said to differ by firmware.
        return Explored.Find(roots, JOB_CONTAINER_RID).Walk()
                .Where(job => job.ClassId == TRACE_JOB_CLASS || job.Attributes.ContainsKey(JOB_INTERPRETATION))
                .Select(job => new Trace((uint) job.RelationId, job.Text(Protocol.Ids.OBJECT_VARIABLE_TYPE_NAME),
                        job.Bool(JOB_ENABLED) ?? job.Bool(JOB_ENABLED_CONFIGURED), job.Bool(JOB_CONTINUING), Time(job, JOB_CREATED),
                        job.Unsigned(JOB_BUFFER_SIZE), job.FirstBlob(JOB_REQUEST), job.FirstBlob(JOB_TRIGGER),
                        job.FirstBlob(JOB_INTERPRETATION), job.FirstBlob(JOB_CLIENT_DATA), job.FirstBlob(JOB_RESULT),
                        job.FirstBlob(JOB_SAMPLES))).ToList();
    }

    internal static List<StoredTrace> ToStoredTraces(List<Explored> roots) {
        return Explored.Find(roots, MEASUREMENTS_RID).Walk().Where(stored => stored.ClassId == MEASUREMENT_CLASS)
                .Select(stored => new StoredTrace((uint) stored.RelationId, stored.Text(Protocol.Ids.OBJECT_VARIABLE_TYPE_NAME),
                        Time(stored, MEASUREMENT_ACTIVATED), Time(stored, MEASUREMENT_SAVED), stored.Unsigned(MEASUREMENT_SEQUENCE),
                        stored.Unsigned(MEASUREMENT_BUFFER_SIZE), stored.FirstBlob(MEASUREMENT_REQUEST),
                        stored.FirstBlob(MEASUREMENT_TRIGGER), stored.FirstBlob(MEASUREMENT_INTERPRETATION),
                        stored.FirstBlob(MEASUREMENT_RESULT), stored.FirstBlob(MEASUREMENT_SAMPLES))).ToList();
    }

    private static ByteWriter Attribute(ByteWriter output, long id, int datatype) {
        return output.U8(Protocol.Element.ATTRIBUTE).VlqU32(id).U8(0).U8(datatype);
    }

    private static void NameAttribute(ByteWriter output, string name) {
        byte[] text = System.Text.Encoding.UTF8.GetBytes(name);
        Attribute(output, Protocol.Ids.OBJECT_VARIABLE_TYPE_NAME, DataType.WSTRING).VlqU32(text.Length).Bytes(text);
    }

    private static void BlobAttribute(ByteWriter output, long id, byte[] value) {
        Attribute(output, id, DataType.BLOB).U8(0).VlqU32(value.Length).Bytes(value);
    }

    /// <summary>A CreateObject payload of one object in a parent. Its IntegrityId goes 11 bytes after its start.</summary>
    private static byte[] CreateObject(long parent, long relationId, long classId, long classFlags, ByteWriter body) {
        return new ByteWriter().U32(parent).U8(0).U8(DataType.UDINT).U8(0).U32(0).U8(Protocol.Element.START_OF_OBJECT)
                .U32(relationId).VlqU32(classId).VlqU32(classFlags).U8(0).Bytes(body.ToByteArray())
                .U8(Protocol.Element.TERMINATING_OBJECT).U32(0).ToByteArray();
    }

    private static void Check(string what, byte[] bytes) {
        if (bytes is not {Length: > 0}) {
            throw new ArgumentException("A job needs a " + what);
        }
    }

    internal static byte[] TracePayload(TraceJob job) {
        Check("request", job.Request);
        Check("trigger", job.Trigger);
        Check("interpretation", job.Interpretation);
        ByteWriter body = new();
        NameAttribute(body, job.Name);
        BlobAttribute(body, JOB_REQUEST, job.Request);
        BlobAttribute(body, JOB_TRIGGER, job.Trigger);
        Attribute(body, JOB_BUFFER_SIZE, DataType.UDINT).VlqU32(job.BufferSize);
        BlobAttribute(body, JOB_INTERPRETATION, job.Interpretation);
        if (job.ClientData != null) {
            BlobAttribute(body, JOB_CLIENT_DATA, job.ClientData);
        }
        if (!job.Permanent) { // a trace job is permanent unless told otherwise
            Attribute(body, JOB_CONTINUING, DataType.BOOL).U8(0);
        }
        return CreateObject(JOB_CONTAINER_RID, Protocol.Ids.GET_NEW_RID_ON_SERVER, TRACE_JOB_CLASS, 0x20, body);
    }

    internal static byte[] WatchPayload(long sessionId, string name, byte[] request, byte[] trigger) {
        Check("request", request);
        Check("trigger", trigger);
        ByteWriter body = new();
        NameAttribute(body, name);
        BlobAttribute(body, JOB_REQUEST, request);
        BlobAttribute(body, JOB_TRIGGER, trigger);
        Attribute(body, JOB_MODIFYING, DataType.BOOL).U8(0);
        return CreateObject(sessionId, Protocol.Ids.GET_NEW_RID_ON_SERVER, WATCH_JOB_CLASS, 0, body);
    }

    /// <summary>The subscription to a block watch job with its reference object.</summary>
    internal static byte[] WatchSubscriptionPayload(long containerId, long sessionId, long job, string name) {
        ByteWriter body = new();
        NameAttribute(body, "Subscription_" + name);
        Attribute(body, Protocol.Ids.SUBSCRIPTION_FUNCTION_CLASS_ID, DataType.USINT).U8(1);
        Attribute(body, Protocol.Ids.SUBSCRIPTION_MISSED_SENDINGS, DataType.UINT).U16(0);
        Attribute(body, Protocol.Ids.SUBSCRIPTION_SUBSYSTEM_ERROR, DataType.LINT).U8(0);
        Attribute(body, Protocol.Ids.SUBSCRIPTION_ROUTE_MODE, DataType.USINT).U8(1);
        Attribute(body, Protocol.Ids.SUBSCRIPTION_ACTIVE, DataType.BOOL).U8(1);
        body.U8(Protocol.Element.ATTRIBUTE).VlqU32(Protocol.Ids.SUBSCRIPTION_REFERENCE_LIST).U8(0x20).U8(DataType.UDINT)
                .VlqU32(3 + 3 * 6).VlqU32(0x80010000L).VlqU32(0).VlqU32(3);
        foreach ((long reference, long attribute) in new[] {(WATCH_RESULT, JOB_RESULT), (WATCH_CREDIT, JOB_CREDIT), (WATCH_ENABLED, JOB_ENABLED)}) {
            body.VlqU32(0x80120001L).VlqU32(reference).VlqU32(sessionId).VlqU32(job).VlqU32(0).VlqU32(attribute);
        }
        Attribute(body, Protocol.Ids.SUBSCRIPTION_CYCLE_TIME, DataType.UDINT).U8(0);
        Attribute(body, Protocol.Ids.SUBSCRIPTION_DISABLED, DataType.USINT).U8(0);
        Attribute(body, Protocol.Ids.SUBSCRIPTION_COUNT, DataType.USINT).U8(0);
        Attribute(body, Protocol.Ids.SUBSCRIPTION_CREDIT_LIMIT, DataType.INT).U16(0xffff);
        Attribute(body, Protocol.Ids.SUBSCRIPTION_TICKS, DataType.UINT).U16(0xffff);
        Attribute(body, 1055, DataType.USINT).U8(0);
        body.U8(Protocol.Element.START_OF_OBJECT).U32(Protocol.Ids.GET_NEW_RID_ON_SERVER).VlqU32(WATCH_REFERENCE_CLASS).U8(0).U8(0);
        NameAttribute(body, "TisSubscriptionRef_" + name);
        Attribute(body, Alarms.SUBSCRIPTION_REFERENCE_TRIGGER_MODE, DataType.USINT).U8(1);
        Attribute(body, WATCH_REFERENCE_ADD_CREDIT, DataType.USINT).U8(0);
        body.U8(Protocol.Element.RELATION).VlqU32(WATCH_REFERENCE_JOB).U32(job).U8(Protocol.Element.TERMINATING_OBJECT);
        return CreateObject(containerId, WATCH_SUBSCRIPTION_RELATION_ID, Protocol.Ids.CLASS_SUBSCRIPTION, 0, body);
    }

    internal static BlockWatchResult ToWatchResult(Notification notification) {
        bool? enabled = null;
        byte[] data = [];
        foreach (Notification.ValueItem item in notification.Items.OfType<Notification.ValueItem>()) {
            byte[] raw = item.Value.RawBytes();
            if (item.Reference == WATCH_ENABLED) {
                enabled = raw.Length == 0 ? null : raw[0] != 0;
            } else if (item.Reference == WATCH_RESULT) {
                data = raw;
            }
        }
        return new BlockWatchResult((uint) notification.SubscriptionId, (uint) notification.SequenceNumber, enabled, data);
    }
}
