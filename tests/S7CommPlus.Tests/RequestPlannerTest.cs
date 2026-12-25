using System.Text;
using Xunit;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;



/// <summary>
/// Splitting batches over requests against s7commplus: tests/S7CommPlus.Tests/Resources/request_plans.txt
/// (integration/request_plan_vectors.py) holds the payloads s7commplus's <c>_request_chunks</c>
/// and payload builders make for DB reads and writes, symbolic reads and subscription groups.
/// </summary>
public class RequestPlannerTest {
    [Fact]
    public void RefusesAValueOfAnotherSizeThanAskedFor() {
        S7CommPlusClient.CheckSize(new byte[4], 4);
        S7CommPlusClient.CheckSize(null, 4); // the PLC could not read it
        foreach (int length in new[] {0, 3, 5}) {
            Assert.Throws<S7CommPlusException>(() => S7CommPlusClient.CheckSize(new byte[4], length));
        }
    }

    private sealed record Range(int Db, long Start, int Size) {}

    private static List<Range> Ranges(string spec) {
        List<Range> output = new();
        foreach (string item in spec.JSplit(",")) {
            string[] parts = item.JSplit(":");
            output.Add(new Range(J.ParseInt(parts[0]), J.ParseLong(parts[1]), J.ParseInt(parts[2])));
        }
        return output;
    }

    private static List<string> Hex<T>(List<RequestPlanner.Chunk<T>> chunks) {
        List<string> output = new();
        foreach (RequestPlanner.Chunk<T> chunk in chunks) {
            output.Add(ByteWriter.Hex(chunk.Payload));
        }
        return output;
    }

    private static List<string> Plan<T>(List<T> items, int maxItems, int maxBytes, int overhead, Func<List<T>, byte[]> build) {
        try {
            return Hex(RequestPlanner.Plan(items, maxItems, maxBytes, overhead, build));
        } catch (ArgumentException) {
            return J.ListOf("error");
        }
    }

    private static List<string> Ours(string kind, int maxItems, int maxBytes, int overhead, string spec) {
        switch (kind) {
            case "db-read":
                return Plan(Ranges(spec), maxItems, maxBytes, overhead, part => {
                    List<Requests.Address> addresses = new();
                    part.ForEach(r => addresses.Add(Requests.RangeAddress(Requests.DbArea(r.Db), Protocol.Ids.DB_VALUE_ACTUAL,
                            r.Start, r.Size)));
                    return Requests.ReadPayload(addresses, Protocol.V2);
                });
            case "db-write":
                return Plan(Ranges(spec), maxItems, maxBytes, overhead, part => {
                    List<Requests.Address> addresses = new();
                    List<byte[]> values = new();
                    foreach (Range r in part) {
                        addresses.Add(Requests.RangeAddress(Requests.DbArea(r.Db), Protocol.Ids.DB_VALUE_ACTUAL, r.Start, r.Size));
                        values.Add(Requests.BlobValue(new byte[r.Size]));
                    }
                    return Requests.WritePayload(addresses, values, Protocol.V2);
                });
            case "symbolic-read": {
                List<SubscriptionItem> items = spec.Split(',').Select(SubscriptionItem.FromAccessSequence).ToList();
                return Plan(items, maxItems, maxBytes, overhead, part => {
                    List<Requests.Address> addresses = new();
                    part.ForEach(i => addresses.Add(Requests.SymbolicAddress(i.AccessArea, i.Lids.Select(lid => (long) lid).ToList(), 0)));
                    return Requests.ReadPayload(addresses, Protocol.V2);
                });
            }
            case "subscriptions":
                return Hex(S7CommPlusClient.SubscriptionGroups(spec.Split(',').Select(SubscriptionItem.FromAccessSequence).ToList(), 0x3C2,
                        new SubscriptionOptions(), maxBytes, overhead));
            default:
                throw new Xunit.Sdk.XunitException("" + kind);
        }
    }

    [Fact]
    public void PlansMatchPython() {
        string text = TestSupport.ReadText("request_plans.txt");
        List<string> lines = J.ListOf(text.JSplit("\\r?\\n", -1));
        int cases = 0;
        for (int i = 0; i < lines.Size(); i++) {
            if (!lines.Get(i).JStartsWith("case\t")) {
                continue;
            }
            string[] head = lines.Get(i).JSplit("\t");
            List<string> expected = new();
            for (i++; lines.Get(i).Length != 0; i++) {
                expected.Add(lines.Get(i));
            }
            TestAssert.Lines(expected, Ours(head[2], J.ParseInt(head[3]), J.ParseInt(head[4]), J.ParseInt(head[5]),
                    head[6]), head[1]);
            cases++;
        }
        Assert.Equal(10, cases);
    }

    [Fact]
    public void SubscriptionGroupsRejectDuplicateReferenceIds() {
        SubscriptionItem a = SubscriptionItem.FromAccessSequence("8A0E0007.A");
        Assert.ThrowsAny<ArgumentException>(() => S7CommPlusClient.SubscriptionGroups([a with { ReferenceId = 2 }, a], 1,
                new SubscriptionOptions(), 900, 27));
        Assert.ThrowsAny<ArgumentException>(() => S7CommPlusClient.SubscriptionGroups([], 1, new SubscriptionOptions(), 900, 27));
        Assert.Empty(RequestPlanner.Plan(new List<int>(), 50, 900, 27, part => new byte[0]));
    }
}
