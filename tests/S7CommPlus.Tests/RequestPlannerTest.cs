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
                List<Subscriptions.Item> items = new();
                foreach (string item in spec.JSplit(",")) {
                    items.Add(Subscriptions.Item.Of(item));
                }
                return Plan(items, maxItems, maxBytes, overhead, part => {
                    List<Requests.Address> addresses = new();
                    part.ForEach(i => addresses.Add(Requests.SymbolicAddress(i.AccessArea, i.Lids, 0)));
                    return Requests.ReadPayload(addresses, Protocol.V2);
                });
            }
            case "subscriptions": {
                List<Subscriptions.Item> items = new();
                foreach (string item in spec.JSplit(",")) {
                    items.Add(Subscriptions.Item.Of(item));
                }
                List<string> output = new();
                foreach (RequestPlanner.Chunk<Subscriptions.Item> group in Client.SubscriptionGroups(items, 0x3C2, 100, 10, maxBytes,
                        overhead)) {
                    output.Add(ByteWriter.Hex(Subscriptions.BuildRequest(0x3C2, group.Items, 100, 10, 1, 0x7fffc001L)
                            .Payload));
                }
                return output;
            }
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
        Subscriptions.Item a = Subscriptions.Item.Of("8A0E0007.A");
        Assert.ThrowsAny<ArgumentException>(() => Client.SubscriptionGroups(J.ListOf(a.WithReferenceId(2), a), 1, 100, 10,
                900, 27));
        Assert.ThrowsAny<ArgumentException>(() => Client.SubscriptionGroups(new List<Subscriptions.Item>(), 1, 100, 10, 900, 27));
        Assert.Empty(RequestPlanner.Plan(new List<int>(), 50, 900, 27, part => new byte[0]));
    }
}
