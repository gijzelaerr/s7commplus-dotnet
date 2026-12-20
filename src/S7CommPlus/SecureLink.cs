using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;

/// <summary>A TLS link inside COTP: the bytes, and what the handshake established.</summary>
interface SecureLink : Link {
    /// <summary>The 32-byte <c>EXPERIMENTAL_OMS</c> exporter secret of a TLS 1.3 session, or null.</summary>
    byte[] OmsSecret();

    /// <summary>SHA-256 of the PLC's certificate, or null.</summary>
    byte[] PeerFingerprint();
}
