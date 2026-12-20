using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>S7CommPlus bytes directly in COTP data TPDUs.</summary>
sealed class PlainLink : Link {
    private readonly IsoTcpTransport transport;

    internal PlainLink(IsoTcpTransport transport) {
        this.transport = transport;
    }

    public void Send(byte[] data) {
        transport.Send(data);
    }

    public byte[] Receive() {
        while (true) {
            byte[] data = transport.Receive();
            if (data.Length > 0) {
                return data;
            }
        }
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
