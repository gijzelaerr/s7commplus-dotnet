using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>S7CommPlus bytes directly in COTP data TPDUs.</summary>
sealed class PlainLink : Link {
    private readonly IsoTcpTransport transport;
    private byte[]? filled;

    internal PlainLink(IsoTcpTransport transport) {
        this.transport = transport;
    }

    public void Send(byte[] data) {
        transport.Send(data);
    }

    public byte[] Receive() {
        if (filled != null) {
            byte[] ready = filled;
            filled = null;
            return ready;
        }
        while (true) {
            byte[] data = transport.Receive();
            if (data.Length > 0) {
                return data;
            }
        }
    }

    public bool WaitReadable(int millis) {
        return filled != null || transport.WaitReadable(millis);
    }

    public bool Fill() {
        if (filled == null) {
            byte[] data = transport.Receive();
            filled = data.Length > 0 ? data : null;
        }
        return filled != null;
    }

    public void SetTimeout(int millis) {
        transport.SetTimeout(millis);
    }

    public bool Connected() {
        return transport.Connected();
    }

    public void Dispose() {
        transport.Dispose();
    }
}
