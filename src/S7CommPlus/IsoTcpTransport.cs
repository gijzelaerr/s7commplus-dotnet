using System.Net;
using System.Net.Sockets;
using System.Text;

namespace S7CommPlus;


/// <summary>
/// TCP, RFC 1006 TPKT and ISO 8073 class 0 COTP, as s7commplus <c>transport.py</c> speaks them:
/// a connection request with calling TSAP <c>0x0600</c>, called TSAP <c>SIMATIC-ROOT-HMI</c>
/// (or <c>-ES</c>, <c>-PG</c>) and TPDU size 1024, then data TPDUs.
/// </summary>
public sealed class IsoTcpTransport : IDisposable {
    internal const int COTP_CR = 0xe0;
    internal const int COTP_CC = 0xd0;
    internal const int COTP_DR = 0x80;
    internal const int COTP_DT = 0xf0;
    /// <summary>The local TSAP of an S7CommPlus client.</summary>
    public const int LOCAL_TSAP = 0x0600;

    private readonly string host;
    private readonly int port;
    private readonly byte[] remoteTsap;
    private Socket socket;
    private NetworkStream stream;
    private int dstRef;
    private int pduSize = 240;
    private int timeout;
    /// <summary>When, on <c>Environment.TickCount64</c>, the reply being read is late.</summary>
    private long deadline;

    /// <summary>A transport to <c>host:port</c>; nothing is sent until it connects.</summary>
    public IsoTcpTransport(string host, int port, ConnectionType type) {
        this.host = host;
        this.port = port;
        this.remoteTsap = type.Tsap();
    }

    /// <summary>Whether the socket is open.</summary>
    public bool Connected() {
        return socket != null;
    }

    /// <summary>The PDU size the peer confirmed.</summary>
    public int PduSize() {
        return pduSize;
    }

    /// <summary>Opens the TCP connection and runs the COTP handshake within <c>timeoutMillis</c>.</summary>
    public void Connect(int timeoutMillis) {
        try {
            socket = ConnectTcp(timeoutMillis);
            SetTimeout(timeoutMillis);
            socket.SendTimeout = timeoutMillis;
            stream = new NetworkStream(socket, ownsSocket: false);
            ByteWriter cr = new ByteWriter().U8(COTP_CR).U16(0).U16(1).U8(0)
                    .U8(0xc1).U8(2).U16(LOCAL_TSAP)
                    .U8(0xc2).U8(remoteTsap.Length).Bytes(remoteTsap)
                    .U8(0xc0).U8(1).U8(0x0a);
            byte[] body = cr.ToByteArray();
            WriteTpkt(ByteWriter.Concat(new byte[] {(byte) body.Length}, body));
            byte[] cc = ReadTpkt();
            ParseConnectionConfirm(cc);
        } catch (Exception e) when (e is IOException || e is SocketException) {
            Dispose();
            if (e is S7CommPlusException) {
                throw;
            }
            throw new S7CommPlusException("COTP connect to " + host + ":" + port + " failed: " + e.Message, e);
        }
    }

    /// <summary>
    /// The first TCP connection one of the host's addresses accepts. Each gets a socket of its own:
    /// Unix systems cannot use one again after a failed connect.
    /// </summary>
    private Socket ConnectTcp(int timeoutMillis) {
        using var cancel = new CancellationTokenSource(timeoutMillis);
        SocketException? failure = null;
        try {
            foreach (IPAddress address in Dns.GetHostAddressesAsync(host, cancel.Token).GetAwaiter().GetResult()) {
                Socket candidate = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                try {
                    candidate.NoDelay = true;
                    candidate.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                    candidate.ConnectAsync(new IPEndPoint(address, port), cancel.Token).AsTask().GetAwaiter().GetResult();
                    return candidate;
                } catch (Exception e) {
                    candidate.Dispose();
                    if (e is not SocketException refused) {
                        throw;
                    }
                    failure = refused;
                }
            }
        } catch (OperationCanceledException) {
            throw new S7CommPlusException.TimeoutException("TCP connect to " + host + ":" + port + " timed out");
        }
        throw failure ?? new SocketException((int) SocketError.HostNotFound);
    }

    private void ParseConnectionConfirm(byte[] data) {
        if (data.Length < 7) {
            throw new S7CommPlusException("Invalid COTP CC: too short");
        }
        if ((data[1] & 0xff) != COTP_CC) {
            throw new S7CommPlusException(J.Format("Expected COTP CC, got 0x%02x", data[1] & 0xff));
        }
        dstRef = ((data[2] & 0xff) << 8) | (data[3] & 0xff);
        int offset = 7;
        while (offset + 2 <= data.Length) {
            int code = data[offset] & 0xff;
            int length = data[offset + 1] & 0xff;
            if (offset + 2 + length > data.Length) {
                break;
            }
            if (code == 0xc0 && length == 1) {
                int exponent = data[offset + 2] & 0xff;
                if (exponent >= 7 && exponent <= 13) {
                    pduSize = 1 << exponent;
                }
            } else if (code == 0xc0 && length == 2) {
                int raw = ((data[offset + 2] & 0xff) << 8) | (data[offset + 3] & 0xff);
                if (raw >= 128 && raw <= 8192) {
                    pduSize = raw;
                }
            }
            offset += 2 + length;
        }
    }

    /// <summary>
    /// Sets how long a whole reply may take, however many reads and frames it comes in; 0 is no
    /// limit. The time runs from this call, and again from each <see cref="Send"/>.
    /// </summary>
    public void SetTimeout(int millis) {
        timeout = millis;
        RestartDeadline();
        if (socket == null) {
            return;
        }
        try {
            socket.ReceiveTimeout = millis;
        } catch (Exception e) when (e is SocketException || e is ObjectDisposedException) {
            // macOS refuses socket options (EINVAL) once the peer has reset the connection.
            Dispose();
            throw new S7CommPlusException.ConnectionLostException("Connection lost: " + e.Message, e);
        }
    }

    private void RestartDeadline() {
        deadline = Environment.TickCount64 + timeout;
    }

    /// <summary>Lets the next read wait only until the deadline.</summary>
    private void LimitRead() {
        if (timeout <= 0) {
            return;
        }
        long left = deadline - Environment.TickCount64;
        if (left <= 0) {
            throw new IOException("Receive timeout", new SocketException((int) SocketError.TimedOut));
        }
        try {
            socket.ReceiveTimeout = (int) left;
        } catch (SocketException) {
            // macOS refuses socket options once the peer has closed; a read then does not wait.
        }
    }

    /// <summary>
    /// Waits up to <c>millis</c> for the peer to send something or to close the connection, without
    /// reading it; a timeout leaves the connection open.
    /// </summary>
    internal bool WaitReadable(int millis) {
        Socket? current = socket;
        if (current == null) {
            throw new S7CommPlusException.ConnectionLostException("Connection lost");
        }
        try {
            return current.Poll(TimeSpan.FromMilliseconds(millis), SelectMode.SelectRead);
        } catch (Exception e) when (e is SocketException || e is ObjectDisposedException) {
            throw new S7CommPlusException.ConnectionLostException("Connection lost: " + e.Message, e);
        }
    }

    private void WriteTpkt(byte[] payload) {
        int length = payload.Length + 4;
        if (length < 7 || length > 65535) {
            throw new S7CommPlusException("Invalid TPKT length: expected 7..65535 bytes");
        }
        stream.Write(new ByteWriter().U8(3).U8(0).U16(length).Bytes(payload).ToByteArray());
    }

    private byte[] ReadExact(int count) {
        byte[] buffer = new byte[count];
        int read = 0;
        while (read < count) {
            int n;
            try {
                LimitRead();
                n = stream.Read(buffer, read, count - read);
            } catch (IOException e) when (e.InnerException is SocketException { SocketErrorCode: SocketError.TimedOut }) {
                Dispose();
                throw new S7CommPlusException.TimeoutException("Receive timeout");
            } catch (Exception e) when (e is IOException || e is SocketException || e is ObjectDisposedException) {
                Dispose();
                throw new S7CommPlusException.ConnectionLostException("Receive failed: " + e.Message, e);
            }
            if (n <= 0) {
                Dispose();
                throw new S7CommPlusException.ConnectionLostException("Connection closed by peer");
            }
            read += n;
        }
        return buffer;
    }

    private byte[] ReadTpkt() {
        byte[] header = ReadExact(4);
        if (header[0] != 3) {
            throw new S7CommPlusException("Invalid TPKT version: " + (header[0] & 0xff));
        }
        int length = ((header[2] & 0xff) << 8) | (header[3] & 0xff);
        if (length < 7) {
            throw new S7CommPlusException("Invalid TPKT length");
        }
        return ReadExact(length - 4);
    }

    /// <summary>Sends one data TPDU.</summary>
    public void Send(byte[] data) {
        if (!Connected()) {
            throw new S7CommPlusException("Not connected");
        }
        try {
            WriteTpkt(ByteWriter.Concat(new byte[] {2, (byte) COTP_DT, (byte) 0x80}, data));
            RestartDeadline();
        } catch (Exception e) when (e is IOException || e is SocketException || e is ObjectDisposedException) {
            Dispose();
            if (e is S7CommPlusException) {
                throw;
            }
            throw new S7CommPlusException.ConnectionLostException("Send failed: " + e.Message, e);
        }
    }

    /// <summary>Receives the data of one data TPDU.</summary>
    public byte[] Receive() {
        if (!Connected()) {
            throw new S7CommPlusException("Not connected");
        }
        byte[] pdu;
        pdu = ReadTpkt();
        if (pdu.Length < 3) {
            throw new S7CommPlusException("Invalid COTP DT: too short");
        }
        if ((pdu[0] & 0xff) != 2) {
            throw new S7CommPlusException("Invalid COTP DT header length");
        }
        if ((pdu[1] & 0xff) != COTP_DT) {
            throw new S7CommPlusException(J.Format("Expected COTP DT, got 0x%02x", pdu[1] & 0xff));
        }
        if ((pdu[2] & 0x7f) != 0) {
            throw new S7CommPlusException("Invalid Class 0 COTP TPDU number");
        }
        return J.CopyOfRange(pdu, 3, pdu.Length);
    }

    public void Dispose() {
        Socket current = socket;
        if (current == null) {
            return;
        }
        socket = null;
        try {
            if (stream != null) {
                byte[] dr = new ByteWriter().U8(6).U8(COTP_DR).U16(dstRef).U16(1).U8(0).U8(0).ToByteArray();
                stream.Write(new ByteWriter().U8(3).U8(0).U16(dr.Length + 4).Bytes(dr).ToByteArray());
            }
        } catch (Exception) {
            // ignore errors while disconnecting
        }
        stream?.Dispose();
        stream = null;
        current.Dispose();
    }
}

/// <summary>The COTP called-TSAP identities of an S7CommPlus client.</summary>
public enum ConnectionType {
    /// <summary>An HMI connection (<c>SIMATIC-ROOT-HMI</c>), the default.</summary>
    HMI,
    /// <summary>An engineering station connection (<c>SIMATIC-ROOT-ES</c>).</summary>
    ES,
    /// <summary>A programming device connection (<c>SIMATIC-ROOT-PG</c>).</summary>
    PG,
}

internal static class ConnectionTypeExtensions {
    /// <summary>The called TSAP of a connection type.</summary>
    public static byte[] Tsap(this ConnectionType type) => Encoding.ASCII.GetBytes(type switch {
        ConnectionType.ES => "SIMATIC-ROOT-ES",
        ConnectionType.PG => "SIMATIC-ROOT-PG",
        _ => "SIMATIC-ROOT-HMI",
    });
}
