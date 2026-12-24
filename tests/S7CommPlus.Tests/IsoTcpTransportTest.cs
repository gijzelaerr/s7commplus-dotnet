using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace S7CommPlus;


public class IsoTcpTransportTest {
    /// <summary>Each byte comes within the timeout, the whole frame does not.</summary>
    [Fact]
    public async Task AFrameThatTricklesInTimesOut() {
        using TcpListener server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        Task plc = Trickle(server);
        using (IsoTcpTransport transport = new IsoTcpTransport(
                "127.0.0.1", ((IPEndPoint) server.LocalEndpoint).Port, ConnectionType.HMI)) {
            await Task.Run(() => transport.Connect(5000));
            transport.SetTimeout(500);
            Stopwatch watch = Stopwatch.StartNew();
            await Assert.ThrowsAsync<S7CommPlusException.TimeoutException>(() => Task.Run(transport.Receive));
            Assert.InRange(watch.ElapsedMilliseconds, 0, 5000);
            Assert.False(transport.Connected());
        }
        await plc;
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
