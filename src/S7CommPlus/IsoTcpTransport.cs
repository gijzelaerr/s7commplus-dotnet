#nullable enable

using System.Net;
using System.Net.Sockets;
using System.Text;

namespace S7CommPlus;

/// <summary>
/// TCP, RFC 1006 TPKT and ISO 8073 class 0 COTP, as s7commplus <c>transport.py</c> speaks them:
/// a connection request with calling TSAP <c>0x0600</c>, called TSAP <c>SIMATIC-ROOT-HMI</c>
/// (or <c>-ES</c>, <c>-PG</c>) and TPDU size 1024, then data TPDUs.
/// </summary>
internal sealed class IsoTcpTransport : IDisposable {
    private const int COTP_CR = 0xe0;
    private const int COTP_CC = 0xd0;
    private const int COTP_DR = 0x80;
    private const int COTP_DT = 0xf0;

    /// <summary>The local TSAP of an S7CommPlus client.</summary>
    private const int LOCAL_TSAP = 0x0600;

    /// <summary>How long the disconnect request of <see cref="Dispose"/> may block, on a peer that takes no bytes.</summary>
    private const int GOODBYE_MILLIS = 100;

    private readonly string host;
    private readonly int port;
    private readonly byte[] remoteTsap;
    private Socket? socket;
    private NetworkStream? stream;
    private int dstRef;

    /// <summary>A transport to <c>host:port</c>; nothing is sent until it connects.</summary>
    internal IsoTcpTransport(string host, int port, ConnectionType type) {
        this.host = host;
        this.port = port;
        remoteTsap = Encoding.ASCII.GetBytes(type switch {
            ConnectionType.EngineeringStation => "SIMATIC-ROOT-ES",
            ConnectionType.ProgrammingDevice => "SIMATIC-ROOT-PG",
            _ => "SIMATIC-ROOT-HMI",
        });
    }

    /// <summary>Whether the socket is open.</summary>
    internal bool Connected => Volatile.Read(ref socket) != null;

    /// <summary>Whether bytes wait to be read, or the peer closed the connection.</summary>
    internal bool HasInput {
        get {
            try {
                return Open().Poll(0, SelectMode.SelectRead);
            } catch (Exception e) when (e is SocketException or ObjectDisposedException) {
                throw Lost("Connection lost", e);
            }
        }
    }

    private Socket Open() {
        return Volatile.Read(ref socket) ?? throw new S7CommPlusConnectionLostException("Connection lost");
    }

    /// <summary>Closes the socket, whose stream cannot be used any more.</summary>
    private S7CommPlusConnectionLostException Lost(string what, Exception cause) {
        Dispose();
        return new S7CommPlusConnectionLostException(what + ": " + cause.Message, cause);
    }

    /// <summary>Opens the TCP connection and runs the COTP handshake.</summary>
    internal async Task ConnectAsync(CancellationToken cancellationToken) {
        try {
            Socket connected = await ConnectTcpAsync(cancellationToken).ConfigureAwait(false);
            stream = new NetworkStream(connected, ownsSocket: false);
            Volatile.Write(ref socket, connected);
            byte[] body = new ByteWriter().U8(COTP_CR).U16(0).U16(1).U8(0)
                    .U8(0xc1).U8(2).U16(LOCAL_TSAP)
                    .U8(0xc2).U8(remoteTsap.Length).Bytes(remoteTsap)
                    .U8(0xc0).U8(1).U8(0x0a).ToByteArray();
            await stream.WriteAsync(Tpkt(ByteWriter.Concat(new byte[] {(byte) body.Length}, body)), cancellationToken)
                    .ConfigureAwait(false);
            CheckConnectionConfirm(await ReadTpktAsync(cancellationToken).ConfigureAwait(false));
        } catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) {
            Dispose();
            throw new S7CommPlusConnectionLostException("Connect to " + host + ":" + port + " failed: " + e.Message, e);
        } catch (Exception) {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// The first TCP connection one of the host's addresses accepts. Each gets a socket of its own:
    /// Unix systems cannot use one again after a failed connect.
    /// </summary>
    private async Task<Socket> ConnectTcpAsync(CancellationToken cancellationToken) {
        SocketException? failure = null;
        foreach (IPAddress address in await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false)) {
            Socket candidate = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try {
                candidate.NoDelay = true;
                candidate.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                candidate.SendTimeout = GOODBYE_MILLIS; // the only synchronous send
                await candidate.ConnectAsync(new IPEndPoint(address, port), cancellationToken).ConfigureAwait(false);
                return candidate;
            } catch (SocketException refused) {
                candidate.Dispose();
                failure = refused;
            } catch (Exception) {
                candidate.Dispose();
                throw;
            }
        }
        throw failure ?? new SocketException((int) SocketError.HostNotFound);
    }

    private void CheckConnectionConfirm(byte[] data) {
        if (data.Length < 7) {
            throw new S7CommPlusException("Invalid COTP CC: too short");
        }
        if (data[1] != COTP_CC) {
            throw new S7CommPlusException(J.Format("Expected COTP CC, got 0x%02x", (int) data[1]));
        }
        dstRef = data[2] << 8 | data[3];
    }

    /// <summary>
    /// Waits until bytes can be read or the connection ends, without reading; safe beside a send, a receive and
    /// <see cref="Dispose"/>, which ends the wait.
    /// </summary>
    internal async Task WaitReadableAsync(CancellationToken cancellationToken) {
        try {
            await Open().ReceiveAsync(Memory<byte>.Empty, SocketFlags.None, cancellationToken).ConfigureAwait(false);
        } catch (Exception e) when (e is SocketException or ObjectDisposedException) {
            Dispose(); // the next use says that the connection is lost
        }
    }

    private static byte[] Tpkt(byte[] payload) {
        int length = payload.Length + 4;
        if (length < 7 || length > 65535) {
            throw new S7CommPlusException("Invalid TPKT length: expected 7..65535 bytes");
        }
        return new ByteWriter().U8(3).U8(0).U16(length).Bytes(payload).ToByteArray();
    }

    private async Task<byte[]> ReadExactAsync(int count, CancellationToken cancellationToken) {
        byte[] buffer = new byte[count];
        try {
            await (stream ?? throw new S7CommPlusConnectionLostException("Connection lost"))
                    .ReadExactlyAsync(buffer, cancellationToken).ConfigureAwait(false);
        } catch (EndOfStreamException) {
            Dispose();
            throw new S7CommPlusConnectionLostException("Connection closed by peer");
        } catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) {
            throw Lost("Receive failed", e);
        }
        return buffer;
    }

    private async Task<byte[]> ReadTpktAsync(CancellationToken cancellationToken) {
        byte[] header = await ReadExactAsync(4, cancellationToken).ConfigureAwait(false);
        if (header[0] != 3) {
            throw new S7CommPlusException("Invalid TPKT version: " + header[0]);
        }
        int length = header[2] << 8 | header[3];
        if (length < 7) {
            throw new S7CommPlusException("Invalid TPKT length");
        }
        return await ReadExactAsync(length - 4, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends one data TPDU.</summary>
    internal async Task SendAsync(byte[] data, CancellationToken cancellationToken) {
        byte[] tpkt = Tpkt(ByteWriter.Concat(new byte[] {2, COTP_DT, 0x80}, data));
        try {
            await (stream ?? throw new S7CommPlusConnectionLostException("Connection lost"))
                    .WriteAsync(tpkt, cancellationToken).ConfigureAwait(false);
        } catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) {
            throw Lost("Send failed", e);
        }
    }

    /// <summary>Receives the data of one data TPDU.</summary>
    internal async Task<byte[]> ReceiveAsync(CancellationToken cancellationToken) {
        byte[] pdu = await ReadTpktAsync(cancellationToken).ConfigureAwait(false);
        if (pdu[0] != 2) {
            throw new S7CommPlusException("Invalid COTP DT header length");
        }
        if (pdu[1] != COTP_DT) {
            throw new S7CommPlusException(J.Format("Expected COTP DT, got 0x%02x", (int) pdu[1]));
        }
        if ((pdu[2] & 0x7f) != 0) {
            throw new S7CommPlusException("Invalid Class 0 COTP TPDU number");
        }
        return J.CopyOfRange(pdu, 3, pdu.Length);
    }

    /// <summary>Sends a disconnect request, best effort, and closes the socket.</summary>
    public void Dispose() {
        Socket? current = Interlocked.Exchange(ref socket, null);
        if (current == null) {
            return;
        }
        try {
            byte[] dr = new ByteWriter().U8(6).U8(COTP_DR).U16(dstRef).U16(1).U8(0).U8(0).ToByteArray();
            current.Send(Tpkt(dr));
        } catch (Exception e) when (e is SocketException or ObjectDisposedException) {
            // the connection is gone
        }
        stream?.Dispose();
        current.Dispose();
    }
}
