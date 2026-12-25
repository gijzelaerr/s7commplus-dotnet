using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>
/// A notification of an alarm subscription (s7commplus-lean <c>Alarm.lean</c>): a notification
/// head without data-change values and, when the next byte is present and not 0, the alarm part:
/// the alarm subscription id, a reserved word, the return value <c>0x81</c> and object trees
/// while the next byte is <c>0xA1</c>.
/// </summary>
internal sealed record RawAlarmNotification(Notification Head, RawAlarmNotification.Section? Alarms) {
    public const int RETURN_VALUE = 0x81;
    /// <summary>The class of an alarm object.</summary>
    public const long ALARM_CLASS_ID = 2681;

    /// <summary>The alarm part: each alarm object as its tree items.</summary>
    public sealed record Section(long SubscriptionId, int Reserved, List<List<Item>> Objects) {
    }

    public static RawAlarmNotification Decode(ByteReader input) {
        Notification Head = Notification.Decode(input);
        if (Head.Items.Count != 0) {
            throw DecodeException.Invalid("alarm notification with data-change values");
        }
        int next = input.Peek();
        if (next <= 0) {
            return new RawAlarmNotification(Head, null);
        }
        long subscriptionId = input.U32();
        int reserved = input.U16();
        int returnValue = input.U8();
        if (returnValue != RETURN_VALUE) {
            throw DecodeException.Invalid("unsupported alarm return value " + returnValue);
        }
        List<List<Item>> objects = new();
        while (input.Peek() == 0xa1) {
            objects.Add(Item.DecodeTree(input));
        }
        return new RawAlarmNotification(Head, new Section(subscriptionId, reserved, objects));
    }

    /// <summary>The subscription id s7commplus reports: the alarm part's when the head's is 0.</summary>
    public long SubscriptionId { get {
        if (Alarms != null && Head.SubscriptionId == 0) {
            return Alarms.SubscriptionId;
        }
        return Head.SubscriptionId;
    } }

    /// <summary>The objects of the alarm class.</summary>
    public List<List<Item>> AlarmObjects() {
        List<List<Item>> result = new();
        if (Alarms != null) {
            foreach (List<Item> obj in Alarms.Objects) {
                if (obj.Count != 0 && obj.Get(0) is Item.ObjectStart
                        && ((Item.ObjectStart) obj.Get(0)).ClassId == ALARM_CLASS_ID) {
                    result.Add(obj);
                }
            }
        }
        return result;
    }
}
