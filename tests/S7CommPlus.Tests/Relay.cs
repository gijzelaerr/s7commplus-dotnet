using System.Net;
using System.Net.Sockets;

namespace S7CommPlus;

/// <summary>
/// A TCP relay between the client and the emulator that can add bytes of its own to what the PLC
/// sends, and counts what the client sent on each connection.
/// </summary>
internal sealed class Relay : IDisposable {
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly int target;
    private readonly object sync = new();
    private readonly List<TcpClient> sockets = new();
    private readonly List<long> sent = new();
    private NetworkStream? toClient;
    private byte[]? beforeReply;

    internal Relay(int target) {
        this.target = target;
        listener.Start();
        new Thread(Accept) {IsBackground = true}.Start();
    }

    internal int Port => ((IPEndPoint) listener.LocalEndpoint).Port;

    /// <summary>The bytes the client sent on each connection, in the order they were opened.</summary>
    internal List<long> Sent() {
        lock (sync) {
            return sent.ToList();
        }
    }

    /// <summary>Sends COTP data the PLC never sent to the client now.</summary>
    internal void Inject(byte[] data) {
        lock (sync) {
            toClient!.Write(Tpdu(data));
        }
    }

    /// <summary>Sends COTP data the PLC never sent to the client ahead of the PLC's next bytes.</summary>
    internal void InjectBeforeReply(byte[] data) {
        lock (sync) {
            beforeReply = Tpdu(data);
        }
    }

    private static byte[] Tpdu(byte[] data) {
        return new ByteWriter().U8(3).U8(0).U16(data.Length + 7).U8(2).U8(0xf0).U8(0x80).Bytes(data).ToByteArray();
    }

    private void Accept() {
        try {
            while (true) {
                TcpClient client = listener.AcceptTcpClient();
                TcpClient plc = new TcpClient();
                plc.Connect(IPAddress.Loopback, target);
                client.NoDelay = plc.NoDelay = true;
                int index;
                lock (sync) {
                    sockets.Add(client);
                    sockets.Add(plc);
                    index = sent.Count;
                    sent.Add(0);
                    toClient = client.GetStream();
                }
                new Thread(() => Copy(client, plc, index)) {IsBackground = true}.Start();
                new Thread(() => Copy(plc, client, -1)) {IsBackground = true}.Start();
            }
        } catch (Exception e) when (e is SocketException || e is ObjectDisposedException || e is InvalidOperationException) {
            // the relay is closed
        }
    }

    private void Copy(TcpClient from, TcpClient to, int index) {
        byte[] buffer = new byte[65536];
        try {
            NetworkStream input = from.GetStream();
            NetworkStream output = to.GetStream();
            for (int n = input.Read(buffer); n > 0; n = input.Read(buffer)) {
                lock (sync) {
                    if (index >= 0) {
                        sent[index] += n;
                    } else if (beforeReply != null) {
                        output.Write(beforeReply);
                        beforeReply = null;
                    }
                    output.Write(buffer, 0, n);
                }
            }
        } catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is InvalidOperationException) {
            // one side closed
        }
        to.Dispose();
        from.Dispose();
    }

    public void Dispose() {
        listener.Stop();
        lock (sync) {
            sockets.ForEach(socket => socket.Dispose());
        }
    }
}
