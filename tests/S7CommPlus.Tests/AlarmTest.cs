using System.Text;
using Xunit;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;



/// <summary>
/// Alarm requests and decoding against s7commplus <c>alarm.py</c>: the S7-1500 reference trace
/// and the explore reply and notifications its tests/test_s7_alarm.py builds.
/// </summary>
public class AlarmTest {
    private const string REFERENCE = "70000cb800040000000000a17fffc00187690000a38169001517537562736372697074696f6e5f3231343734363732"
            + "3635a3883a000202a3876a00030000a3876b000900a38810000202a38811000101a3881820040388808480000000a38819000400a3881a"
            + "000400a3881b000200a3881c000200a3881d0007000aa3881e0003ffffa15101000194660000a381690015125337704472697665725f41"
            + "6c61726d696e67a3876d000203a3946310030a0000000000000000000000000000000000000000a3bc33200301ffffa3bf75200400a3bf"
            + "6d000101a4946400000008a2a200000000";
    private const string TEXTS_AND_FILTER = "a3bc33200301ffffa3bf75200400a3bf6d000101";
    private const string ALARM_OBJECT = "a18a7e000194790000a3946e000d8a7e0001002a0000a3946f000203a3947000030100a39f6f000801a3bd6d"
            + "000411a381690015064d6f746f7231a3bd0500140003686d69a39471001700000a719b13001000000000075bcd159b141014060109747970"
            + "652d696e666f9080800500000000000000000302000401000100010090a8817e0000000000000000030bfe093d46362b53322d473100";
    private const string TEXTS = "a3951b4014a09c80010004496e666fa09c80020011416c61726d204031256440204035257340a0a480020005416c65727400";

    private static byte[] Unhex(string text) {
        return ByteWriter.Unhex(text);
    }

    [Fact]
    public void SubscriptionMatchesTheReferenceTrace() {
        Assert.Equal(REFERENCE, ByteWriter.Hex(Alarms.SubscriptionRequest(0x70000cb8L, null, null, 10, true)));
        Assert.Equal(REFERENCE.Replace(TEXTS_AND_FILTER, ""), ByteWriter.Hex(Alarms.SubscriptionRequest(0x70000cb8L, null, null, 10, false)));
        string filters = ByteWriter.Hex(Alarms.SubscriptionRequest(0x12345678L, J.ListOf(1031L, 1033L), J.ListOf(256, 257), -1, true));
        Assert.True(filters.Contains("a3bc3320030201000101a3bf7520040288078809"), filters);
        Assert.True(filters.Contains("a3881d0007ffff"), filters);
        Assert.ThrowsAny<ArgumentException>(() => Alarms.SubscriptionRequest(1, J.ListOf(1033L), null, 10, false));
        Assert.ThrowsAny<ArgumentException>(() => Alarms.SubscriptionRequest(1, null, null, 256, true));
        Assert.Equal("00000008946b010100000a946e946f9470947194759f6fbd058169bd6d951b0000000000", ByteWriter.Hex(Alarms.ExploreRequest()));
        Assert.True(Alarms.TextsAndDomainFilter(false, "1;6ES7 512-1DK01-0AB0 ;V2.9"));
        Assert.False(Alarms.TextsAndDomainFilter(false, "1;6ES7 214-1AG40-0XB0 ;V4.2"));
        Assert.False(Alarms.TextsAndDomainFilter(true, null));
    }

    [Fact]
    public void ParsesTheExploreReply() {
        byte[] reply = Unhex("000000000804" + ALARM_OBJECT + TEXTS + "a2");
        List<Alarms.Alarm> alarms = Alarms.ParseExplore(reply, J.ListOf(1031L));
        Assert.Equal(1, alarms.Size());
        Alarms.Alarm alarm = alarms.Get(0);
        Assert.Equal(unchecked((long) 0x8a7e0001002a0000UL), alarm.CpuAlarmId);
        Assert.Equal(3, alarm.AllStatesInfo);
        Assert.Equal(256, alarm.Domain);
        Assert.Equal(1, alarm.MessageType);
        Assert.Equal(17, alarm.SequenceCounter);
        Assert.Equal("Motor1", alarm.Name);
        Assert.Equal("coming", alarm.State);
        Assert.Equal(123456789L, alarm.Timestamp);
        Assert.Equal("hmi".JGetBytes(Encoding.UTF8), alarm.HmiInfo);
        Assert.Equal(new byte[] {0, 4}, alarm.AssociatedValues.Get(1));
        Assert.Equal(Unhex("fe093d46362b53322d4731"), alarm.AssociatedValues.Get(5));
        Assert.Equal(1, alarm.Texts.Size());
        Alarms.AlarmText text = alarm.Texts.Get(1031L);
        Assert.Equal("Info", text.InfoText);
        Assert.Equal("Alarm 4 =F6+S2-G1", text.Text);
        Assert.Equal(9, text.AdditionalTexts.Size());
        Assert.Equal("Alert", Alarms.ParseExplore(reply, null).Get(0).Texts.Get(1033L).Text);

        S7CommPlusException e = Assert.ThrowsAny<S7CommPlusException>(() => Alarms.ParseExplore(Unhex("c0808080808081ffff00000000"), null));
        Assert.True(e.Message.Contains("Alarm browse failed"), e.Message);
        Assert.ThrowsAny<S7CommPlusException>(() => Alarms.ParseExplore(Unhex("0000"), null));
    }

    [Fact]
    public void ParsesNotifications() {
        string head = "3311223344000000000000050c0100" + "11223344000081";
        Alarms.Notification n = Alarms.ParseNotification(Unhex(head + ALARM_OBJECT + TEXTS + "a2"), null);
        Assert.Equal(0x11223344L, n.SubscriptionId);
        Assert.Equal(5, n.CreditTick);
        Assert.Equal(12, n.SequenceNumber);
        Assert.Equal(1, n.SubscriptionChangeCounter);
        Assert.Equal("Alert", n.Alarms.Get(0).Texts.Get(1033L).Text);

        Alarms.Notification noTexts = Alarms.ParseNotification(Unhex(head + ALARM_OBJECT + "a2"), null);
        Assert.Equal(unchecked((long) 0x8a7e0001002a0000UL), noTexts.Alarms.Get(0).CpuAlarmId);
        Assert.True(noTexts.Alarms.Get(0).Texts.IsEmpty());

        string timed = "3311223344000000000000050c" + "0000000000000102" + "07" + "00" + "11223344000081";
        Alarms.Notification t = Alarms.ParseNotification(Unhex(timed + ALARM_OBJECT + "a2"), null);
        Assert.Equal(0x102L, t.Timestamp);
        Assert.Equal(7, t.SubscriptionChangeCounter);
        Assert.Equal(1, t.Alarms.Size());
        Assert.ThrowsAny<S7CommPlusException>(() => Alarms.ParseNotification(Unhex("33112233440000"), null));
    }

    [Fact]
    public void InterpolatesAssociatedValuesAsPython() {
        List<Alarms.Blob> values = J.ListOf(new Alarms.Blob(0x02000008L, Unhex("40200000")), new Alarms.Blob(0x02000007L, Unhex("fffffff9")),
                new Alarms.Blob(0x02000001L, Unhex("01")), new Alarms.Blob(0x0200003eL, Unhex("0005000200680069")));
        Assert.Equal("v= 2.50", AlarmTextFiller.Fill("v=@0%5.2f@", values, null, 0));
        Assert.Equal("-7 fffffff9 -7", AlarmTextFiller.Fill("@1%d@ @1%x@ @1%s@", values, null, 0));
        Assert.Equal("True", AlarmTextFiller.Fill("@2%s@", values, null, 0));
        Assert.Equal("hi!", AlarmTextFiller.Fill("@3%s@!", values, null, 0));
        Assert.Equal("@9%d@", AlarmTextFiller.Fill("@9%d@", values, null, 0));
        Assert.Equal("2", AlarmTextFiller.Fill("@0%d@", values, null, 0));
        Assert.Equal("-7.000000", AlarmTextFiller.Fill("@1%f@", values, null, 0));
    }
}
