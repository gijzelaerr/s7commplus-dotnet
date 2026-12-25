#nullable enable

namespace S7CommPlus;

/// <summary>Where S7CommPlus bytes travel: COTP data directly, or TLS records inside COTP data.</summary>
/// <remarks>
/// One call at a time, except <see cref="WaitReadableAsync"/>, <see cref="Connected"/> and <c>Dispose</c>. A canceled send
/// or receive may leave half a frame on the stream, so the caller closes the link.
/// </remarks>
internal interface Link : IDisposable {
    bool Connected { get; }

    /// <summary>Whether <see cref="FillAsync"/> has something to read: bytes, or the end of the connection.</summary>
    bool HasInput { get; }

    Task SendAsync(byte[] data, CancellationToken cancellationToken);

    /// <summary>The next chunk of received bytes (never empty).</summary>
    Task<byte[]> ReceiveAsync(CancellationToken cancellationToken);

    /// <summary>Waits for bytes from the PLC, or for the end of the connection, without reading them.</summary>
    Task WaitReadableAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Reads one TPDU that has started to arrive, and returns whether <see cref="ReceiveAsync"/> has bytes to give without
    /// waiting: an empty TPDU or a TLS record without application data gives none.
    /// </summary>
    Task<bool> FillAsync(CancellationToken cancellationToken);

    /// <summary>Tells the PLC, before <c>Dispose</c>, that nothing more follows.</summary>
    Task EndAsync(CancellationToken cancellationToken);
}

/// <summary>A TLS link inside COTP: the bytes, and what the handshake established.</summary>
internal interface SecureLink : Link {
    /// <summary>The 32-byte <c>EXPERIMENTAL_OMS</c> exporter secret of a TLS 1.3 session, or null.</summary>
    byte[]? OmsSecret { get; }

    /// <summary>SHA-256 of the PLC's certificate, or null.</summary>
    byte[]? PeerFingerprint { get; }
}
