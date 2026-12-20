using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>Where S7CommPlus bytes travel: COTP data directly, or TLS records inside COTP data.</summary>
interface Link : IDisposable {
    void Send(byte[] data);

    /// <summary>The next chunk of received bytes (never empty).</summary>
    byte[] Receive();

    void SetTimeout(int millis);

    bool Connected();


}
