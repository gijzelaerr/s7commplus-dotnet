using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>
/// Data subscriptions: the CreateObject request, notification parsing and the routing of
/// notifications to their subscriptions, ported from s7commplus <c>subscription.py</c> (whose
/// layout follows thomas-v2/S7CommPlusDriver and the TIA Portal captures of python-snap7 GH-710).
/// </summary>
public static class Subscriptions {
    /// <summary>One symbolic variable of a subscription; a <c>referenceId</c> of 0 means its 1-based position.</summary>
    public sealed record Item {
        public long AccessArea { get; }
        public List<long> Lids { get; }
        public long? AccessSubArea { get; }
        public long SymbolCrc { get; }
        public long ReferenceId { get; }

        public Item(long AccessArea, IEnumerable<long> Lids, long? AccessSubArea, long SymbolCrc, long ReferenceId) {
            this.AccessArea = AccessArea;
            this.Lids = new List<long>(Lids);
            this.AccessSubArea = AccessSubArea;
            this.SymbolCrc = SymbolCrc;
            this.ReferenceId = ReferenceId;
            if (this.Lids.IsEmpty()) {
                throw new ArgumentException("a subscription item requires at least one LID");
            }
            CheckU32("access area", AccessArea);
            CheckU32("symbol CRC", SymbolCrc);
            CheckU32("reference id", ReferenceId);
            foreach (long lid in Lids) {
                CheckU32("LID", lid);
            }
            if (AccessSubArea != null) {
                CheckU32("access sub-area", AccessSubArea.Value);
            }
        }

        /// <summary>This item with another reference id (0: its 1-based position in the subscription).</summary>
        public Item WithReferenceId(long id) {
            return new Item(AccessArea, Lids, AccessSubArea, SymbolCrc, id);
        }

        /// <summary>An item for a browsed tag, with symbol CRC 0 like named reads (PLCs reject the browsed CRC).</summary>
        public static Item Of(Tag tag) {
            return new Item(tag.AccessArea, tag.Lids, null, 0, 0);
        }

        /// <summary>An item from a <c>Browse()</c> access sequence such as <c>"8A0E0007.A.2"</c>.</summary>
        public static Item Of(string accessSequence) {
            string[] parts = accessSequence.JSplit("\\.", -1);
            if (parts.Length < 2) {
                throw new ArgumentException("access sequence must contain an access area and at least one LID");
            }
            List<long> Lids = new();
            for (int i = 1; i < parts.Length; i++) {
                Lids.Add(J.ParseLong(parts[i], 16));
            }
            return new Item(J.ParseLong(parts[0], 16), Lids, null, 0, 0);
        }

        /// <summary>The explicit sub-area, else a data block's value or a controller area's.</summary>
        public long ResolvedSubArea() {
            if (AccessSubArea != null) {
                return AccessSubArea.Value;
            }
            return (AccessArea & 0xffff0000L) == Protocol.Ids.DB_ACCESS_AREA_BASE ? Protocol.Ids.DB_VALUE_ACTUAL
                    : Protocol.Ids.CONTROLLER_AREA_VALUE_ACTUAL;
        }
    }

    private static void CheckU32(string what, long value) {
        if (value < 0 || value > 0xffffffffL) {
            throw new ArgumentException(what + " must fit in an unsigned 32-bit integer");
        }
    }

    /// <summary>One notification: values (raw big-endian bytes) and item errors by reference id.</summary>
    public sealed record Notification(long SubscriptionId, int CreditTick, long SequenceNumber, int ChangeCounter, Dictionary<long, byte[]> Values, Dictionary<long, int> Errors, long? TimestampMicroseconds, byte[] TrailingData) {}

    /// <summary>Queue and sequence-loss counters of one subscription.</summary>
    public sealed record Diagnostics(long SubscriptionId, int QueuedNotifications, long DroppedNotifications, long MissedSequenceUpdates) {}

    /// <summary>A CreateObject payload and the number of trailing bytes the IntegrityId goes before.</summary>
    public sealed record Request(byte[] Payload, int IntegrityTail) {}


    private static ByteWriter Attribute(ByteWriter output, long id) {
        return output.U8(0xa3).VlqU32(id);
    }

    private static byte[] ReferenceList(List<Item> items, int changeCounter) {
        List<long> values = new(J.ListOf(0x80000000L | ((long) (changeCounter & 0xff) << 16), 0L, (long) items.Size()));
        HashSet<long> used = new();
        for (int i = 0; i < items.Size(); i++) {
            Item item = items.Get(i);
            long reference = item.ReferenceId != 0 ? item.ReferenceId : i + 1;
            if (!used.Add(reference)) {
                throw new ArgumentException("duplicate subscription reference id " + reference);
            }
            values.AddAll(J.ListOf(0x80040000L | (1 + item.Lids.Size()), reference, 0L, item.AccessArea, item.SymbolCrc,
                    item.ResolvedSubArea()));
            values.AddAll(item.Lids);
        }
        ByteWriter output = new ByteWriter().U8(0x20).U8(DataType.UDINT).VlqU32(values.Size());
        foreach (long value in values) {
            output.VlqU32(value);
        }
        return output.ToByteArray();
    }

    /// <summary>The CreateObject of a subscription in the session's subscription container.</summary>
    public static Request BuildRequest(long containerId, List<Item> items, long cycleMs, int creditLimit, int changeCounter,
            long relationId) {
        if (items.IsEmpty()) {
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
        } catch (Exception e) when (e is not IOException) {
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
        } catch (Exception e) when (e is not IOException) {
            throw new S7CommPlusException("Malformed subscription notification: " + e.Message, e);
        }
    }

    /// <summary>What it takes to recreate one data subscription after a reconnect.</summary>
    public sealed record Spec(long SubscriptionId, List<Item> Items, long CycleMs, int CreditLimit, int CreditStep, int QueueSize, List<Action<Notification>> Callbacks) {
    }

    /// <summary>
    /// Outcome of <c>Client.Resubscribe()</c>: <c>restored</c> maps each old subscription id to
    /// the id of the recreated subscription; <c>failed</c> maps the old id of every subscription
    /// that could not be recreated to its error, and those stay pending for another try.
    /// </summary>
    public sealed record RestoreResult(Dictionary<long, long> Restored, Dictionary<long, Exception> Failed) {
    }

    private sealed class State {
        internal List<Item> items = [];
        internal long cycleMs;
        internal int changeCounter;
        internal int creditLimit;
        internal int creditStep;
        internal int queueSize;
        internal LinkedList<Notification> queue = new();
        internal List<Action<Notification>> callbacks = new();
        internal long dropped;
        internal long missed;
        internal long? lastSequence;
        internal int nextCreditLimit;

        internal State(int changeCounter, int creditLimit, int creditStep, int queueSize) {
            this.changeCounter = changeCounter;
            this.creditLimit = creditLimit;
            this.creditStep = creditStep;
            this.queueSize = queueSize;
            this.nextCreditLimit = creditLimit;
        }

        internal void Enqueue(Notification notification) {
            if (queue.Size() >= queueSize) {
                queue.RemoveFirst();
                dropped++;
            }
            queue.AddLast(notification);
        }
    }

    /// <summary>Bounded routing of notifications to subscriptions (s7commplus <c>SubscriptionRegistry</c>).</summary>
    internal sealed class Registry {
        private const int ORPHAN_QUEUE_SIZE = 100;
        private readonly Dictionary<long, State> states = new();
        private readonly LinkedList<Notification> orphans = new();
        private readonly HashSet<long> retired = new();
        internal long unmatched;

        // In the order they were lost. Ids are per session: one waiting from an earlier session can
        // equal the id of a live one, so this is not keyed by id.
        private readonly List<Spec> restorable = new();

        internal void Register(long id, int changeCounter, int creditLimit, int creditStep, int queueSize) {
            Register(id, [], 100, changeCounter, creditLimit, creditStep, queueSize);
        }

        internal void Register(long id, List<Item> items, long cycleMs, int changeCounter, int creditLimit, int creditStep,
                int queueSize) {
            if (queueSize <= 0) {
                throw new ArgumentException("queue size must be positive");
            }
            State state = new State(changeCounter, creditLimit, creditStep, queueSize);
            state.items = J.ListCopyOf(items);
            state.cycleMs = cycleMs;
            retired.Remove(id);
            states.Put(id, state);
            LinkedList<Notification> kept = new();
            foreach (Notification n in orphans) {
                if (n.SubscriptionId == id && n.ChangeCounter == changeCounter) {
                    state.Enqueue(n);
                } else {
                    kept.AddLast(n);
                }
            }
            orphans.Clear();
            orphans.AddAll(kept);
        }

        internal void Unregister(long id) {
            states.Remove(id);
            retired.Add(id);
            orphans.RemoveIf(n => n.SubscriptionId == id);
        }

        /// <summary>
        /// Drops every subscription, remembering the live ones so they can be recreated. What an
        /// earlier clear remembered and is not recreated yet stays remembered.
        /// </summary>
        internal void Clear() {
            states.ForEach((id, state) => restorable.Add(new Spec(id, state.items, state.cycleMs, state.creditLimit,
                    state.creditStep, state.queueSize, state.callbacks)));
            states.Clear();
            orphans.Clear();
            retired.Clear();
        }

        internal bool Contains(long id) {
            return states.ContainsKey(id);
        }

        internal bool IsEmpty() {
            return states.IsEmpty();
        }

        /// <summary>Subscriptions lost with the last session and not recreated yet.</summary>
        internal List<Spec> PendingRestore() {
            return J.ListCopyOf(restorable);
        }

        /// <summary>Stops remembering <paramref name="restored"/>, one of <c>PendingRestore</c>: by identity, as two can be equal.</summary>
        internal void MarkRestored(Spec restored) {
            restorable.RemoveAll(spec => ReferenceEquals(spec, restored));
        }

        internal void ForgetPendingRestore() {
            restorable.Clear();
        }

        private State State(long id) {
            State state = states.Get(id);
            if (state == null) {
                throw new ArgumentException(J.Format("Unknown subscription: 0x%x", id));
            }
            return state;
        }

        internal void AddCallback(long id, Action<Notification> callback) {
            State(id).callbacks.Add(callback);
        }

        internal void RemoveCallback(long id, Action<Notification> callback) {
            State(id).callbacks.Remove(callback);
        }

        /// <summary>Routes a notification; returns the credit limit to send, -1 for none, or null if unmatched.</summary>
        internal int? Route(Notification notification) {
            State state = states.Get(notification.SubscriptionId);
            if (state == null) {
                if (retired.Contains(notification.SubscriptionId)) {
                    unmatched++;
                    return null;
                }
                if (orphans.Size() >= ORPHAN_QUEUE_SIZE) {
                    unmatched++;
                    orphans.RemoveFirst();
                }
                orphans.AddLast(notification);
                return null;
            }
            if (notification.ChangeCounter != state.changeCounter) {
                state.dropped++;
                return null;
            }
            if (state.lastSequence != null && notification.SequenceNumber > state.lastSequence + 1) {
                state.missed += notification.SequenceNumber - state.lastSequence.Value - 1;
            }
            state.lastSequence = notification.SequenceNumber;
            state.Enqueue(notification);
            foreach (Action<Notification> callback in J.ListCopyOf(state.callbacks)) {
                callback(notification);
            }
            if (state.creditLimit > 0 && state.creditStep > 0 && notification.CreditTick >= state.nextCreditLimit - 1) {
                int next = (state.nextCreditLimit + state.creditStep) % 255;
                state.nextCreditLimit = next == 0 ? state.creditStep : next;
                return state.nextCreditLimit;
            }
            return -1;
        }

        internal Notification Pop(long id) {
            return State(id).queue.PollFirst();
        }

        /// <summary>A queued notification of any subscription, or null.</summary>
        internal Notification PopAny() {
            foreach (State state in states.Values) {
                Notification notification = state.queue.PollFirst();
                if (notification != null) {
                    return notification;
                }
            }
            return null;
        }

        internal Diagnostics Diagnostics(long id) {
            State state = State(id);
            return new Diagnostics(id, state.queue.Size(), state.dropped, state.missed);
        }
    }
}
