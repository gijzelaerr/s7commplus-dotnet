using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace S7CommPlus;


public class TimeoutTest {
    /// <summary>Each byte comes within the timeout, the whole frame does not.</summary>
    [Fact]
    public async Task AFrameThatTricklesInTimesOut() {
        using TcpListener server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        Task plc = Trickle(server);
        await using (S7CommPlusClient client = new("127.0.0.1", new S7CommPlusClientOptions {
                Port = ((IPEndPoint) server.LocalEndpoint).Port, RequestTimeout = TimeSpan.FromMilliseconds(500),
                ConnectTimeout = TimeSpan.FromMilliseconds(1500)})) {
            Stopwatch watch = Stopwatch.StartNew();
            await Assert.ThrowsAsync<S7CommPlusTimeoutException>(() => client.ConnectAsync());
            Assert.InRange(watch.ElapsedMilliseconds, 0, 5000);
            Assert.False(client.IsConnected);
        }
        await plc;
    }

    [Fact]
    public async Task ConnectingCanBeCanceled() {
        using TcpListener server = new TcpListener(IPAddress.Loopback, 0); // accepts, and never answers
        server.Start();
        await using S7CommPlusClient client = new("127.0.0.1", new S7CommPlusClientOptions {
            Port = ((IPEndPoint) server.LocalEndpoint).Port, ConnectTimeout = TimeSpan.FromSeconds(30)});
        using CancellationTokenSource stop = new(200);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.ConnectAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.False(client.IsConnected);
    }

    private static async Task Trickle(TcpListener server) {
        using TcpClient client = await server.AcceptTcpClientAsync();
        NetworkStream stream = client.GetStream();
        await stream.WriteAsync(Convert.FromHexString("0300000e09d00001000100c0010a"));
        await stream.WriteAsync(new byte[] {3, 0, 1, 0});
        try {
            // 252 bytes would complete the frame.
            for (int i = 0; i < 250; i++) {
                await stream.WriteAsync(new byte[1]);
                await Task.Delay(100);
            }
        } catch (IOException) {
            // the client closed the connection
        }
    }
}
