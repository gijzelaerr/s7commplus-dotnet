using System.Text;
using Xunit;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;



/// <summary>Subscription requests and notifications against s7commplus <c>subscription.py</c> vectors.</summary>
public class SubscriptionTest {
    [Fact]
    public void RequestMatchesPython() {
        Subscriptions.Request request = Subscriptions.BuildRequest(0x3c2, J.ListOf(
                new Subscriptions.Item(0x8a0e0006L, J.ListOf(0x10L), null, 0, 0),
                new Subscriptions.Item(82, J.ListOf(1L, 2L), null, 0x1234, 7)), 250, 10, 3, 0x7fffc001L);
        Assert.Equal("000003c200040000000000a17fffc00187690000a38169001517537562736372697074696f6e5f32313437343637323635"
                + "a3883a000200a3876a00030000a3876b000900a38810000214a38811000101a3881820041288808c800000028880908002010088"
                + "d0b88006009376108880908003070052a4349d180102a388190004817aa3881b000200a3881c000200a3881d0007000aa3881e00"
                + "03ffffa3881f000200a200000000", ByteWriter.Hex(request.Payload));
        Assert.Equal(156, request.IntegrityTail);
        Assert.Equal("7040002500000004e88969001200000000896a001300896b0004000000000000",
                ByteWriter.Hex(Subscriptions.DeleteRequest(0x70400025L, 2)));
        Assert.ThrowsAny<ArgumentException>(() => Subscriptions.BuildRequest(1, J.ListOf(
                new Subscriptions.Item(82, J.ListOf(1L), null, 0, 1), new Subscriptions.Item(82, J.ListOf(2L), null, 0, 1)),
                100, 10, 1, 1));
    }

    [Fact]
    public void ParsesTheTiaPortalNotificationOfIssue710() {
        // python-snap7 GH-710, after the V3 frame header and HMAC (s7commplus tests/test_s7_subscription.py).
        byte[] data = ByteWriter.Unhex("337040002504000000000000050192000000070014001801000006278ab08c18c456364dfc0dd0800000000f000000"
                + "920000000800020092000000090001000000000000");
        Subscriptions.Notification n = Subscriptions.Parse(data);
        Assert.Equal(0x70400025L, n.SubscriptionId);
        Assert.Equal(5, n.SequenceNumber);
        Assert.Equal(1, n.ChangeCounter);
        Assert.Null(n.TimestampMicroseconds);
        Assert.Equal("01000006278ab08c18c456364dfc0dd0800000000f000000", ByteWriter.Hex(n.Values.Get(7L)));
        Assert.Equal(new byte[] {0}, n.Values.Get(8L));
        Assert.Equal(new byte[] {0}, n.Values.Get(9L));
        Assert.Equal(0x70400025L, Subscriptions.SubscriptionId(data));
        Assert.ThrowsAny<S7CommPlusException>(() => Subscriptions.Parse(ByteWriter.Unhex("3370400025040000")));
        Assert.ThrowsAny<S7CommPlusException>(() => Subscriptions.Parse(ByteWriter.Unhex("33704000250400000000000005017700")));
    }

    [Fact]
    public void CreditsAreReplenishedAsPythonDoes() {
        Subscriptions.Registry registry = new Subscriptions.Registry();
        registry.Register(5, 1, 3, 2, 10);
        // Ticks 0 and 1 need nothing; at tick 2 (limit - 1) the limit moves on to 5, then at 4 to 7.
        int[] expected = {-1, -1, 5, -1, 7};
        for (int tick = 0; tick < expected.Length; tick++) {
            Subscriptions.Notification n = new Subscriptions.Notification(5, tick, tick + 1, 1, new(),
                    new(), null, new byte[0]);
            TestAssert.Equal<int?>(expected[tick], registry.Route(n), "tick " + tick);
        }
        Assert.Equal(5, registry.Diagnostics(5).QueuedNotifications);
        // A wrong change counter is dropped; an unknown id is held until it is registered.
        Assert.Null(registry.Route(new Subscriptions.Notification(5, 0, 9, 2, new(), new(), null, new byte[0])));
        Assert.Equal(1, registry.Diagnostics(5).DroppedNotifications);
        Assert.Null(registry.Route(new Subscriptions.Notification(6, 0, 1, 4, new(), new(), null, new byte[0])));
        registry.Register(6, 4, 10, 5, 10);
        Assert.Equal(1, registry.Diagnostics(6).QueuedNotifications);
    }

    [Fact]
    public void ClearRemembersTheLiveSubscriptionsForResubscribe() {
        Subscriptions.Registry registry = new Subscriptions.Registry();
        Subscriptions.Item a = Subscriptions.Item.Of("8A0E0007.A");
        registry.Register(5, J.ListOf(a), 250, 1, 20, 7, 3);
        registry.Register(6, J.ListOf(a), 100, 2, 10, 5, 10);
        registry.Unregister(6); // deleted ones are not restored
        Action<Subscriptions.Notification> callback = n => { };
        registry.AddCallback(5, callback);
        registry.Clear();
        registry.Clear(); // nothing live: keeps what the first clear remembered
        Subscriptions.Spec spec = Assert.Single(registry.PendingRestore());
        Assert.Equal((5L, 250L, 20, 7, 3), (spec.SubscriptionId, spec.CycleMs, spec.CreditLimit, spec.CreditStep, spec.QueueSize));
        Assert.Equal(new[] {a}, spec.Items);
        Assert.Equal(new[] {callback}, spec.Callbacks);
        registry.MarkRestored(spec);
        Assert.Empty(registry.PendingRestore());
        registry.Register(7, J.ListOf(a), 100, 3, 10, 5, 10);
        registry.Clear();
        registry.ForgetPendingRestore();
        Assert.Empty(registry.PendingRestore());
    }

    private static int[] PendingQueueSizes(Subscriptions.Registry registry) {
        return registry.PendingRestore().Select(spec => spec.QueueSize).ToArray();
    }

    [Fact]
    public void WaitingSubscriptionsSurviveAnotherLostSession() {
        // s7commplus-python #317: one that could not be restored yet, then others live when the next session ends.
        Subscriptions.Registry registry = new Subscriptions.Registry();
        registry.Register(5, 1, 10, 5, 1);
        registry.Clear();
        registry.Register(6, 1, 10, 5, 2);
        registry.Clear();
        Assert.Equal(new[] {1, 2}, PendingQueueSizes(registry));
    }

    [Fact]
    public void WaitingSubscriptionsWithTheSameOldIdStayApart() {
        // s7commplus-python #318: ids are per session, so the PLC gives the same id again.
        Subscriptions.Registry registry = new Subscriptions.Registry();
        registry.Register(5, 1, 10, 5, 1);
        registry.Clear();
        registry.Register(5, 1, 10, 5, 2);
        registry.Unregister(5); // deletes the live one only
        Assert.Equal(new[] {1}, PendingQueueSizes(registry));
        registry.Register(5, 1, 10, 5, 3);
        registry.Register(6, 1, 10, 5, 4);
        registry.Clear();
        Assert.Equal(new[] {1, 3, 4}, PendingQueueSizes(registry));
        registry.MarkRestored(registry.PendingRestore()[1]);
        Assert.Equal(new[] {1, 4}, PendingQueueSizes(registry));
    }
}
