#nullable enable

namespace S7CommPlus;

/// <summary>S7CommPlus bytes directly in COTP data TPDUs.</summary>
internal sealed class PlainLink : Link {
    private readonly IsoTcpTransport transport;
    private byte[]? filled;

    internal PlainLink(IsoTcpTransport transport) {
        this.transport = transport;
    }

    public bool Connected => transport.Connected;

    public bool HasInput => filled != null || transport.HasInput;

    public Task SendAsync(byte[] data, CancellationToken cancellationToken) {
        return transport.SendAsync(data, cancellationToken);
    }

    public async Task<byte[]> ReceiveAsync(CancellationToken cancellationToken) {
        while (true) {
            if (filled != null) {
                byte[] ready = filled;
                filled = null;
                return ready;
            }
            await FillAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public Task WaitReadableAsync(CancellationToken cancellationToken) {
        return transport.WaitReadableAsync(cancellationToken);
    }

    public async Task<bool> FillAsync(CancellationToken cancellationToken) {
        if (filled == null) {
            byte[] data = await transport.ReceiveAsync(cancellationToken).ConfigureAwait(false);
            filled = data.Length > 0 ? data : null;
        }
        return filled != null;
    }

    public Task EndAsync(CancellationToken cancellationToken) {
        return Task.CompletedTask;
    }

    public void Dispose() {
        transport.Dispose();
    }
}
