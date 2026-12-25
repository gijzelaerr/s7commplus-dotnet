using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>
/// Data subscriptions: the CreateObject request, notification parsing and the routing of
/// notifications to their subscriptions, ported from s7commplus <c>subscription.py</c> (whose
/// layout follows thomas-v2/S7CommPlusDriver and the TIA Portal captures of python-snap7 GH-710).
/// </summary>
internal static class Subscriptions {
    /// <summary>The explicit sub-area, else a data block's value or a controller area's.</summary>
    private static long SubArea(SubscriptionItem item) {
        return item.AccessSubArea ?? ((item.AccessArea & 0xffff0000L) == Protocol.Ids.DB_ACCESS_AREA_BASE
                ? Protocol.Ids.DB_VALUE_ACTUAL : Protocol.Ids.CONTROLLER_AREA_VALUE_ACTUAL);
    }

    private static void CheckU32(string what, long value) {
        if (value < 0 || value > 0xffffffffL) {
            throw new ArgumentException(what + " must fit in an unsigned 32-bit integer");
        }
    }

    /// <summary>One notification: values (raw big-endian bytes) and item errors by reference id.</summary>
    public sealed record Notification(long SubscriptionId, int CreditTick, long SequenceNumber, int ChangeCounter, Dictionary<long, byte[]> Values, Dictionary<long, int> Errors, long? TimestampMicroseconds, byte[] TrailingData) {}

    /// <summary>A CreateObject payload and the number of trailing bytes the IntegrityId goes before.</summary>
    public sealed record Request(byte[] Payload, int IntegrityTail) {}


    private static ByteWriter Attribute(ByteWriter output, long id) {
        return output.U8(0xa3).VlqU32(id);
    }

    private static byte[] ReferenceList(IReadOnlyList<SubscriptionItem> items, int changeCounter) {
        List<long> values = new(J.ListOf(0x80000000L | ((long) (changeCounter & 0xff) << 16), 0L, (long) items.Count));
        HashSet<long> used = new();
        for (int i = 0; i < items.Count; i++) {
            SubscriptionItem item = items[i];
            if (item.Lids.Count == 0) {
                throw new ArgumentException("A subscription item needs at least one LID");
            }
            long reference = item.ReferenceId != 0 ? item.ReferenceId : i + 1;
            if (!used.Add(reference)) {
                throw new ArgumentException("duplicate subscription reference id " + reference);
            }
            values.AddAll(J.ListOf(0x80040000L | (1 + item.Lids.Count), reference, 0L, item.AccessArea, item.SymbolCrc,
                    SubArea(item)));
            values.AddRange(item.Lids.Select(lid => (long) lid));
        }
        ByteWriter output = new ByteWriter().U8(0x20).U8(DataType.UDINT).VlqU32(values.Size());
        foreach (long value in values) {
            output.VlqU32(value);
        }
        return output.ToByteArray();
    }

    /// <summary>The CreateObject of a subscription in the session's subscription container.</summary>
    public static Request BuildRequest(long containerId, IReadOnlyList<SubscriptionItem> items, long cycleMs, int creditLimit, int changeCounter,
            long relationId) {
        if (items.Count == 0) {
            throw new ArgumentException("a subscription requires at least one item");
        }
        CheckU32("cycle time", cycleMs);
        if (creditLimit < -1 || creditLimit > 0x7fff) {
            throw new ArgumentException("credit limit must be -1 or a signed 16-bit positive value");
        }
        if (changeCounter < 1 || changeCounter > 0xff) {
            throw new ArgumentException("change counter must be between 1 and 255");
        }
        ByteWriter output = new ByteWriter().U32(containerId).U8(0).U8(DataType.UDINT).VlqU32(0).U32(0);
        int requestSet = output.Size;
        output.U8(0xa1).U32(relationId).VlqU32(Protocol.Ids.CLASS_SUBSCRIPTION).VlqU32(0).VlqU32(0);
        byte[] name = ("Subscription_" + relationId).JGetBytes(Encoding.UTF8);
        Attribute(output, Protocol.Ids.OBJECT_VARIABLE_TYPE_NAME).U8(0).U8(DataType.WSTRING).VlqU32(name.Length).Bytes(name);
        Attribute(output, Protocol.Ids.SUBSCRIPTION_FUNCTION_CLASS_ID).U8(0).U8(DataType.USINT).U8(0);
        Attribute(output, Protocol.Ids.SUBSCRIPTION_MISSED_SENDINGS).U8(0).U8(DataType.UINT).U16(0);
        Attribute(output, Protocol.Ids.SUBSCRIPTION_SUBSYSTEM_ERROR).U8(0).U8(DataType.LINT).VlqI64(0);
        Attribute(output, Protocol.Ids.SUBSCRIPTION_ROUTE_MODE).U8(0).U8(DataType.USINT).U8(0x14);
        Attribute(output, Protocol.Ids.SUBSCRIPTION_ACTIVE).U8(0).U8(DataType.BOOL).U8(1);
        Attribute(output, Protocol.Ids.SUBSCRIPTION_REFERENCE_LIST).Bytes(ReferenceList(items, changeCounter));
        Attribute(output, Protocol.Ids.SUBSCRIPTION_CYCLE_TIME).U8(0).U8(DataType.UDINT).VlqU32(cycleMs);
        Attribute(output, Protocol.Ids.SUBSCRIPTION_DISABLED).U8(0).U8(DataType.USINT).U8(0);
        Attribute(output, Protocol.Ids.SUBSCRIPTION_COUNT).U8(0).U8(DataType.USINT).U8(0);
        Attribute(output, Protocol.Ids.SUBSCRIPTION_CREDIT_LIMIT).U8(0).U8(DataType.INT).U16(creditLimit & 0xffff);
        Attribute(output, Protocol.Ids.SUBSCRIPTION_TICKS).U8(0).U8(DataType.UINT).U16(0xffff);
        Attribute(output, 1055).U8(0).U8(DataType.USINT).U8(0);
        output.U8(0xa2).U32(0);
        byte[] payload = output.ToByteArray();
        return new Request(payload, payload.Length - requestSet);
    }

    /// <summary>The DeleteObject of one subscription.</summary>
    public static byte[] DeleteRequest(long subscriptionId, int qualifierVersion) {
        return new ByteWriter().U32(subscriptionId).U8(0).Bytes(Requests.ObjectQualifier(0, qualifierVersion)).U32(0)
                .ToByteArray();
    }

    /// <summary>A CreateObject reply's return value and object ids (s7commplus <c>parse_create_object_session_id</c>).</summary>
    internal sealed record Created(long ReturnValue, List<long> ObjectIds) {}

    internal static Created ParseCreated(byte[] reply) {
        try {
            Vlq.Decoded returnValue = Vlq.DecodeUInt64(reply, 0);
            int offset = returnValue.Consumed;
            int count = offset < reply.Length ? reply[offset] & 0xff : 0;
            offset++;
            List<long> ids = new();
            for (int i = 0; i < count; i++) {
                Vlq.Decoded id = Vlq.DecodeUInt32(reply, offset);
                offset += id.Consumed;
                ids.Add(id.Value);
            }
            return new Created(returnValue.Value, ids);
        } catch (Exception e) when (e is not S7CommPlusException) {
            throw new S7CommPlusException("Malformed CreateObject reply: " + e.Message, e);
        }
    }

    private static long U32(byte[] data, int offset) {
        if (offset + 4 > data.Length) {
            throw DecodeException.Invalid("truncated");
        }
        return (data[offset] & 0xffL) << 24 | (data[offset + 1] & 0xffL) << 16 | (data[offset + 2] & 0xffL) << 8
                | (data[offset + 3] & 0xffL);
    }

    /// <summary>A notification value, including the padded BLOB form Siemens sends: its bytes and length.</summary>
    private static RawValues.Decoded Value(byte[] data, int offset) {
        if (data.Length >= offset + 4 && (data[offset] & 0x70) == 0 && (data[offset + 1] & 0xff) == DataType.BLOB
                && data[offset + 2] == 0) {
            Vlq.Decoded length = Vlq.DecodeUInt32(data, offset + 3);
            int start = offset + 3 + length.Consumed;
            long end = start + length.Value;
            if (end > data.Length) {
                throw DecodeException.Invalid("subscription BLOB value is truncated");
            }
            return new RawValues.Decoded(J.CopyOfRange(data, start, (int) end), (int) end - offset);
        }
        return RawValues.Decode(data, offset);
    }

    /// <summary>The subscription id of a notification (from its opcode on).</summary>
    public static long SubscriptionId(byte[] data) {
        if (data.Length < 5 || (data[0] & 0xff) != Protocol.OPCODE_NOTIFICATION) {
            throw new S7CommPlusException("expected an S7CommPlus notification with a subscription ID");
        }
        try {
            return U32(data, 1);
        } catch (DecodeException e) {
            throw new S7CommPlusException(e.Message, e);
        }
    }

    /// <summary>Parses a notification (from its opcode on), as s7commplus <c>parse_subscription_notification</c>.</summary>
    public static Notification Parse(byte[] data) {
        try {
            if (data.Length == 0 || (data[0] & 0xff) != Protocol.OPCODE_NOTIFICATION) {
                throw DecodeException.Invalid("expected an S7CommPlus notification");
            }
            if (data.Length < 12) {
                throw DecodeException.Invalid("subscription notification header is truncated");
            }
            int offset = 1;
            long subscriptionId = U32(data, offset);
            offset += 4 + 6;
            int creditTick = data[offset++] & 0xff;
            Vlq.Decoded sequence = Vlq.DecodeUInt32(data, offset);
            offset += sequence.Consumed;
            if (offset >= data.Length) {
                throw DecodeException.Invalid("subscription notification change counter is missing");
            }
            long? timestamp = null;
            int changeCounter = data[offset] & 0xff;
            offset++;
            if (changeCounter == 0) {
                offset--;
                if (data.Length < offset + 9) {
                    throw DecodeException.Invalid("subscription notification timestamp is truncated");
                }
                long t = 0;
                for (int i = 0; i < 8; i++) {
                    t = t << 8 | data[offset + i];
                }
                timestamp = t;
                offset += 8;
                changeCounter = data[offset++] & 0xff;
            }
            Dictionary<long, byte[]> values = new();
            Dictionary<long, int> errors = new();
            while (offset < data.Length) {
                int status = data[offset++] & 0xff;
                if (status == 0) {
                    break;
                }
                if (status == 0x92) {
                    long reference = U32(data, offset);
                    offset += 4;
                    RawValues.Decoded v = Value(data, offset);
                    offset += v.Consumed;
                    values.Put(reference, v.Bytes);
                } else if (status == 0x9b) {
                    Vlq.Decoded reference = Vlq.DecodeUInt32(data, offset);
                    offset += reference.Consumed;
                    RawValues.Decoded v = Value(data, offset);
                    offset += v.Consumed;
                    values.Put(reference.Value, v.Bytes);
                } else if (status == 0x03 || status == 0x13) {
                    long reference = U32(data, offset);
                    offset += 4;
                    errors.Put(reference, status);
                } else {
                    throw DecodeException.Invalid(J.Format("unsupported subscription item status 0x%02X", status));
                }
            }
            return new Notification(subscriptionId, creditTick, sequence.Value, changeCounter,
                    J.MapCopyOf(values), J.MapCopyOf(errors), timestamp,
                    J.CopyOfRange(data, offset, data.Length));
        } catch (Exception e) when (e is not S7CommPlusException) {
            throw new S7CommPlusException("Malformed subscription notification: " + e.Message, e);
        }
    }
}
