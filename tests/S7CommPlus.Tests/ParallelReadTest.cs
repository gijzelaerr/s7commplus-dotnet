using System.Net;
using System.Net.Sockets;
using Xunit;

namespace S7CommPlus;

/// <summary>Reads and browses of several requests against a server that plays back the replies of s7commplus's emulator.</summary>
public class ParallelReadTest {
    /// <summary>COTP confirm, CreateObject, SessionSetup, protection level (refused).</summary>
    private static readonly string[] Setup = [
        "0300000e09d00001000100c0010a",
        "0300004002f0807201003132000004ca00000000000002018780808001a100000001000000a38231000401a38232000201a38232000401a20000000072010000",
        "0300001c02f0807201000d3200000542000000010000000072010000",
        "0300001f02f080720100103200000586000000020000001002000072010000",
    ];

    /// <summary>The data blocks DB1 and DB2.</summary>
    private const string TwoBlocks = "0300008602f0807201007732000004bb000000030000a10000000393580000a381690015140050004c004300500072006f00"
            + "6700720061006da18a0e0001940e0000a38169001506004400420031a39359000401a30200048800a2a18a0e0002940e0000"
            + "a38169001506004400420032a39359000402a30200048800a2a20000000072010000";
    /// <summary>The type-info RID of DB1; refused for DB2, as for a data block in load memory only.</summary>
    private const string TwoTypeInfos = "0300002602f08072010017320000054c00000004000001001292000001000211000072010000";
    private const string OneTypeInfo = "0300002402f08072010015320000054c0000000400000100129200000100000072010000";
    private const string TypeObjects = "030000c002f080720100b132000004bb000000050000a10000021984163000a38169001500a192000001837f2000a3816900"
            + "1500a38308000c80000003a38314000400a3841100058ca1cea58fb7f48000a38b5e000404a38b5f000801a3846300170000"
            + "06068c070004048c080004008c0900040400a3831a00058ca1cea58fb7f48000a3831c000b0001a3831d000400ab00140200"
            + "00800900000000000000078ac008000000000000ac00070576616c7565000000a2a20000000072010000";

    private static byte[] Value(byte sequence, byte value) {
        byte[] reply = Convert.FromHexString("0300002602f08072010017320000054c00000003000001001400040001020300000072010000");
        reply[19] = sequence;
        reply[27] = value;
        return reply;
    }

    private static byte[] Refusal(byte sequence) {
        return Numbered("0300001d02f0807201000e320000054c00000003001100000072010000", sequence);
    }

    private static byte[] Numbered(string hex, byte sequence) {
        byte[] reply = Convert.FromHexString(hex);
        reply[19] = sequence;
        return reply;
    }

    private static async Task ReadRequest(NetworkStream stream) {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header);
        await stream.ReadExactlyAsync(new byte[((header[2] << 8) | header[3]) - 4]);
    }

    [Fact]
    public async Task ALargeReadSendsAtMostMaxParallelRequestsAhead() {
        using TcpListener server = new(IPAddress.Loopback, 0);
        server.Start();
        await using S7CommPlusClient client = Client(server);
        Task plc = Task.Run(async () => {
            using TcpClient socket = await server.AcceptTcpClientAsync();
            NetworkStream stream = await PlaySetup(socket);
            await ReadRequest(stream);
            await ReadRequest(stream);
            await Task.Delay(100);
            Assert.False(stream.DataAvailable, "a third request came before the first reply");
            await stream.WriteAsync(Value(3, 10));
            await ReadRequest(stream);
            await stream.WriteAsync(Value(4, 11));
            await stream.WriteAsync(Value(5, 12));
        });
        await client.ConnectAsync();
        IReadOnlyList<byte[]?> values = await client.ReadDbAsync([new DbRange(1, 0, 4), new DbRange(1, 4, 4), new DbRange(1, 8, 4)]);
        Assert.Equal(new byte[] {10, 11, 12}, values.Select(value => value![0]));
        await plc;
    }

    [Fact]
    public async Task ARefusedRequestLeavesTheSessionUsable() {
        using TcpListener server = new(IPAddress.Loopback, 0);
        server.Start();
        await using S7CommPlusClient client = Client(server);
        Task plc = Task.Run(async () => {
            using TcpClient socket = await server.AcceptTcpClientAsync();
            NetworkStream stream = await PlaySetup(socket);
            await ReadRequest(stream);
            await ReadRequest(stream);
            await stream.WriteAsync(Refusal(3));
            await stream.WriteAsync(Value(4, 11));
            await ReadRequest(stream);
            await stream.WriteAsync(Value(5, 12));
        });
        await client.ConnectAsync();
        IReadOnlyList<byte[]?> values = await client.ReadDbAsync([new DbRange(1, 0, 4), new DbRange(1, 4, 4)]);
        Assert.Null(values[0]);
        Assert.Equal(11, values[1]![0]);
        Assert.True(client.IsConnected);
        Assert.Equal(12, (await client.ReadDbAsync(1, 8, 4))[0]);
        await plc;
    }

    [Fact]
    public async Task ABrowseAsksForAllDataBlocksInOneRequest() {
        Assert.Equal(["DB1.value"], await Browse(Numbered(TwoBlocks, 3), Numbered(TwoTypeInfos, 4), Numbered(TypeObjects, 5)));
    }

    [Fact]
    public async Task ABrowseAsksForEachDataBlockWhenThePlcRefusesTheRequest() {
        Assert.Equal(["DB1.value"], await Browse(Numbered(TwoBlocks, 3), Refusal(4), Numbered(OneTypeInfo, 5), Refusal(6),
                Numbered(TypeObjects, 7)));
    }

    /// <summary>The names a browse finds when the PLC gives these replies.</summary>
    private static async Task<List<string>> Browse(params byte[][] replies) {
        using TcpListener server = new(IPAddress.Loopback, 0);
        server.Start();
        await using S7CommPlusClient client = new("127.0.0.1", new S7CommPlusClientOptions {
            Port = ((IPEndPoint) server.LocalEndpoint).Port});
        Task plc = Task.Run(async () => {
            using TcpClient socket = await server.AcceptTcpClientAsync();
            NetworkStream stream = await PlaySetup(socket);
            foreach (byte[] reply in replies) {
                await ReadRequest(stream);
                await stream.WriteAsync(reply);
            }
        });
        await client.ConnectAsync();
        List<string> names = (await client.BrowseAsync()).Select(tag => tag.Name).ToList();
        await plc;
        return names;
    }

    private static S7CommPlusClient Client(TcpListener server) {
        return new S7CommPlusClient("127.0.0.1", new S7CommPlusClientOptions {
            Port = ((IPEndPoint) server.LocalEndpoint).Port, MaxItemsPerRequest = 1, MaxParallelRequests = 2});
    }

    private static async Task<NetworkStream> PlaySetup(TcpClient socket) {
        NetworkStream stream = socket.GetStream();
        foreach (string reply in Setup) {
            await ReadRequest(stream);
            await stream.WriteAsync(Convert.FromHexString(reply));
        }
        return stream;
    }
}
