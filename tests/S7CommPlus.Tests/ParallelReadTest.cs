using System.Net;
using System.Net.Sockets;
using Xunit;

namespace S7CommPlus;

/// <summary>Reads of several requests against a server that plays back the replies of s7commplus's emulator.</summary>
public class ParallelReadTest {
    /// <summary>COTP confirm, CreateObject, SessionSetup, protection level (refused).</summary>
    private static readonly string[] Setup = [
        "0300000e09d00001000100c0010a",
        "0300004002f0807201003132000004ca00000000000002018780808001a100000001000000a38231000401a38232000201a38232000401a20000000072010000",
        "0300001c02f0807201000d3200000542000000010000000072010000",
        "0300001f02f080720100103200000586000000020000001002000072010000",
    ];

    private static byte[] Value(byte sequence, byte value) {
        byte[] reply = Convert.FromHexString("0300002602f08072010017320000054c00000003000001001400040001020300000072010000");
        reply[19] = sequence;
        reply[27] = value;
        return reply;
    }

    private static byte[] Refusal(byte sequence) {
        byte[] reply = Convert.FromHexString("0300001d02f0807201000e320000054c00000003001100000072010000");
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
