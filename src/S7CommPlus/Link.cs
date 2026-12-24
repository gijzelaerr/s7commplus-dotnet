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

    /// <summary>Waits up to <c>millis</c> for bytes from the PLC, without reading them. Safe beside another thread's use.</summary>
    bool WaitReadable(int millis);

    /// <summary>
    /// Reads one TPDU that has started to arrive, and returns whether <c>Receive</c> has bytes to give
    /// without waiting: an empty TPDU or a TLS record without application data gives none.
    /// </summary>
    bool Fill();

}
