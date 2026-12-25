using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>
/// A subscription notification (opcode <c>0x33</c>), from its opcode to the end of its item
/// list, as s7commplus-lean <c>Notification.lean</c> decodes it: the subscription object id,
/// three reserved words, the credit tick, the sequence number (VLQ), an optional timestamp
/// (present when the next byte is 0) and the change counter, then items up to status <c>0x00</c>.
/// </summary>
internal sealed record Notification(long SubscriptionId, int[] Reserved, int CreditTick, long SequenceNumber, long Timestamp, int ChangeCounter, List<Notification.NotificationItem> Items) {
    public const int OPCODE = 0x33;


    public bool HasTimestamp() {
        return Timestamp >= 0;
    }

    /// <summary>One item of a notification.</summary>
    public interface NotificationItem {
        /// <summary>The item's reference.</summary>
        long Reference { get; }
    }

    /// <summary>Status <c>0x92</c> (reference fixed-width) or <c>0x9B</c> (reference VLQ): a value.</summary>
    public sealed record ValueItem(long Reference, Value Value, bool VlqReference) : NotificationItem {}

    /// <summary>Status <c>0x03</c> or <c>0x13</c>: the item could not be read.</summary>
    public sealed record ErrorItem(int Status, long Reference) : NotificationItem {}

    public byte[] Encode() {
        ByteWriter output = new ByteWriter().U8(OPCODE).U32(SubscriptionId).U16(Reserved[0]).U16(Reserved[1])
                .U16(Reserved[2]).U8(CreditTick).VlqU32(SequenceNumber);
        if (HasTimestamp()) {
            output.U64(Timestamp);
        }
        output.U8(ChangeCounter);
        foreach (NotificationItem item in Items) {
            if (item is ValueItem) {
                ValueItem v = (ValueItem) item;
                if (v.VlqReference) {
                    output.U8(0x9b).VlqU32(v.Reference);
                } else {
                    output.U8(0x92).U32(v.Reference);
                }
                output.Bytes(v.Value.Encode());
            } else {
                ErrorItem e = (ErrorItem) item;
                output.U8(e.Status).U32(e.Reference);
            }
        }
        return output.U8(0).ToByteArray();
    }

    /// <summary>Decodes a notification from its opcode to the end of its item list.</summary>
    public static Notification Decode(ByteReader input) {
        int opcode = input.U8();
        if (opcode != OPCODE) {
            throw DecodeException.Invalid("expected a notification, got opcode " + opcode);
        }
        long SubscriptionId = input.U32();
        int[] Reserved = {input.U16(), input.U16(), input.U16()};
        int CreditTick = input.U8();
        long sequence = input.VlqU32();
        long Timestamp = -1;
        int first = input.U8();
        int ChangeCounter;
        if (first == 0) {
            input.Seek(input.Offset - 1);
            Timestamp = input.U64();
            ChangeCounter = input.U8();
        } else {
            ChangeCounter = first;
        }
        List<NotificationItem> Items = new();
        while (true) {
            int status = input.U8();
            if (status == 0x00) {
                break;
            } else if (status == 0x92) {
                long reference = input.U32();
                Items.Add(new ValueItem(reference, Value.Decode(input), false));
            } else if (status == 0x9b) {
                long reference = input.VlqU32();
                Items.Add(new ValueItem(reference, Value.Decode(input), true));
            } else if (status == 0x03 || status == 0x13) {
                Items.Add(new ErrorItem(status, input.U32()));
            } else {
                throw DecodeException.Invalid("unsupported notification item status " + status);
            }
        }
        return new Notification(SubscriptionId, Reserved, CreditTick, sequence, Timestamp, ChangeCounter, Items);
    }
}
