using System.Text;
using Xunit;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;



/// <summary>Subscription requests and notifications against s7commplus <c>subscription.py</c> vectors.</summary>
public class SubscriptionTest {
    [Fact]
    public void RequestMatchesPython() {
        Subscriptions.Request request = Subscriptions.BuildRequest(0x3c2, [new SubscriptionItem(0x8a0e0006, [0x10]),
                new SubscriptionItem(82, [1, 2]) {SymbolCrc = 0x1234, ReferenceId = 7}], 250, 10, 3, 0x7fffc001L);
        Assert.Equal("000003c200040000000000a17fffc00187690000a38169001517537562736372697074696f6e5f32313437343637323635"
                + "a3883a000200a3876a00030000a3876b000900a38810000214a38811000101a3881820041288808c800000028880908002010088"
                + "d0b88006009376108880908003070052a4349d180102a388190004817aa3881b000200a3881c000200a3881d0007000aa3881e00"
                + "03ffffa3881f000200a200000000", ByteWriter.Hex(request.Payload));
        Assert.Equal(156, request.IntegrityTail);
        Assert.Equal("7040002500000004e88969001200000000896a001300896b0004000000000000",
                ByteWriter.Hex(Subscriptions.DeleteRequest(0x70400025L, 2)));
        Assert.ThrowsAny<ArgumentException>(() => Subscriptions.BuildRequest(1, [
                new SubscriptionItem(82, [1]) {ReferenceId = 1}, new SubscriptionItem(82, [2]) {ReferenceId = 1}],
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

    private readonly object session = new();
    private readonly SubscriptionRouter router = new();

    public SubscriptionTest() {
        router.BeginSession(session);
    }

    private static SubscriptionRouter.Spec Spec(long id, int queueSize = 10, int creditLimit = 10, int creditStep = 5) {
        return new(id, [SubscriptionItem.FromAccessSequence("8A0E0007.A")],
                new SubscriptionOptions {QueueSize = queueSize, CreditLimit = creditLimit, CreditStep = creditStep});
    }

    private static Subscriptions.Notification Notification(long id, int tick, long sequence, int changeCounter = 1) {
        return new(id, tick, sequence, changeCounter, new(), new(), null, []);
    }

    /// <summary>A frame of subscription 0x70400025 with sequence number 5, change counter 1 and credit tick 0.</summary>
    private static byte[] Frame() => ByteWriter.Unhex("337040002504000000000000050192000000080000000000");

    [Fact]
    public void CreditsAreReplenishedAsPythonDoes() {
        router.Add(session, Spec(5, creditLimit: 3, creditStep: 2), 1);
        // Ticks 0 and 1 need nothing; at tick 2 (limit - 1) the limit moves on to 5, then at 4 to 7.
        int?[] expected = {null, null, 5, null, 7};
        for (int tick = 0; tick < expected.Length; tick++) {
            TestAssert.Equal(expected[tick], router.Route(Notification(5, tick, tick + 1)), "tick " + tick);
        }
        Assert.Equal(5, router.Diagnostics(5).Queued);
        Assert.Null(router.Route(Notification(5, 0, 9, changeCounter: 2))); // of an earlier subscription
        Assert.Equal(1, router.Diagnostics(5).Dropped);
    }

    [Fact]
    public void AFullQueueDropsTheOldestAndGapsAreCounted() {
        router.Add(session, Spec(5, queueSize: 2), 1);
        foreach (long sequence in new[] {1, 2, 5}) {
            router.Route(Notification(5, 0, sequence));
        }
        Assert.Equal(new SubscriptionDiagnostics(5, 2, 1, 2), router.Diagnostics(5));
        Assert.Equal(new long?[] {2, 5, null}, Enumerable.Range(0, 3).Select(_ => router.Pop(null)?.SequenceNumber));
    }

    [Fact]
    public void ANotificationMayComeBeforeItsSubscriptionIsKnown() {
        const long id = 0x70400025;
        router.Dispatch(session, Frame());
        Assert.Null(router.Pop(null));
        Task arrival = router.NextArrival;
        router.Add(session, Spec(id), 1);
        Assert.True(arrival.IsCompleted);
        Assert.Equal(5, router.Pop(id)!.SequenceNumber);
        router.Remove(id);
        router.Dispatch(session, Frame()); // late: dropped, also when the PLC gives the id again
        router.Add(session, Spec(id), 1);
        Assert.Null(router.Pop(id));
        router.Remove(id);
        router.AddAlarms(session, id); // now that of an alarm subscription
        router.Dispatch(session, Frame());
        Assert.Equal(Frame(), router.PopAlarms());
        router.Dispatch(session, Frame());
        router.Remove(id);
        Assert.Null(router.PopAlarms());
    }

    [Fact]
    public void FramesOfAnEndedSessionAreDropped() {
        const long id = 0x70400025;
        router.EndSession();
        Assert.Throws<S7CommPlusConnectionLostException>(() => router.Add(session, Spec(id), 1));
        Assert.Throws<S7CommPlusConnectionLostException>(() => router.AddAlarms(session, id));
        object next = new();
        router.BeginSession(next);
        router.Add(next, Spec(id), 1);
        router.Dispatch(session, Frame());
        Assert.Null(router.Pop(id));
        router.Dispatch(next, Frame());
        Assert.NotNull(router.Pop(id));
    }

    [Fact]
    public void AnEndedSessionLeavesItsSubscriptionsAsLost() {
        router.Add(session, Spec(5, 1), 1);
        router.Add(session, Spec(6, 2), 1);
        router.Remove(6); // deleted ones are not made again
        router.EndSession();
        router.EndSession(); // nothing live: keeps what the first one remembered
        SubscriptionRouter.Spec spec = Assert.Single(router.Lost());
        Assert.Equal((5, 1), (spec.SubscriptionId, spec.Options.QueueSize));
        Assert.True(router.HasSubscriptions);
        router.MarkRestored(spec);
        Assert.Empty(router.Lost());
        router.BeginSession(session);
        router.Add(session, Spec(7), 1);
        router.EndSession();
        router.ForgetLost();
        Assert.False(router.HasSubscriptions);
    }

    [Fact]
    public void LostSubscriptionsWithTheSameOldIdStayApart() {
        // s7commplus-python #317 and #318: some wait when the next session ends, and the PLC gives the same id again.
        void Live(params int[] queueSizes) {
            router.BeginSession(session);
            for (int i = 0; i < queueSizes.Length; i++) {
                router.Add(session, Spec(5 + i, queueSizes[i]), 1);
            }
        }
        int[] Lost() => router.Lost().Select(spec => spec.Options.QueueSize).ToArray();
        Live(1);
        router.EndSession();
        Live(2);
        router.Remove(5); // the live one only
        Assert.Equal([1], Lost());
        Live(3, 4);
        router.EndSession();
        Assert.Equal([1, 3, 4], Lost());
        router.MarkRestored(router.Lost()[1]);
        Assert.Equal([1, 4], Lost());
    }
}
