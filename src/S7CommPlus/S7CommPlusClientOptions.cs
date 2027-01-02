#nullable enable

namespace S7CommPlus;

/// <summary>The settings of an <see cref="S7CommPlusClient"/>, fixed for its lifetime.</summary>
public sealed class S7CommPlusClientOptions {
    /// <summary>The TCP port of the PLC (102).</summary>
    public int Port { get; init; } = 102;

    /// <summary>What the client says it is (an HMI).</summary>
    public ConnectionType ConnectionType { get; init; } = ConnectionType.Hmi;

    /// <summary>
    /// The ServerSession.Role to ask the PLC for (none). 2 is what an HMI sends; 1 is what TIA Portal sends, and
    /// with it an S7-1200 was reported to refuse the client while TIA Portal is online.
    /// </summary>
    public uint? SessionRole { get; init; }

    /// <summary>How long each step of the connect may take: TCP, the TLS handshake, the session (5 s).</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How long the whole reply to a request may take (5 s).</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// <see cref="RequestTimeout"/> for the requests that list the PLC program, which a large program answers slowly
    /// (30 s): browsing, block properties, comments, alarms and the CPU state.
    /// </summary>
    public TimeSpan BrowseTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Runs the session over TLS; without it the session is a plain or a V1 SessionKey one.</summary>
    public TlsOptions? Tls { get; init; }

    /// <summary>The user name for a PLC with user management (UMAC); needs TLS.</summary>
    public string? Username { get; init; }

    /// <summary>The access-level or user password to log in with on every connect.</summary>
    public string? Password { get; init; }

    /// <summary>
    /// The bundled public key (<c>FF:HHHHHHHHHHHHHHHH</c>) for the V1 SessionKey of a PLC that names only its key family,
    /// or none. Without it the client tries each bundled key of the family.
    /// </summary>
    public string? SessionKeyFingerprint { get; init; }

    /// <summary>
    /// The time between renewals of the V1 SessionKey (25 minutes), which the PLC lets expire;
    /// <see cref="Timeout.InfiniteTimeSpan"/> disables them.
    /// </summary>
    public TimeSpan SessionKeyRenewalInterval { get; init; } = TimeSpan.FromMinutes(25);

    /// <summary>The most items one request of a larger read or write carries (50); 0 is no limit.</summary>
    public int MaxItemsPerRequest { get; init; } = 50;

    /// <summary>
    /// The largest request frame, in bytes, that a larger read or write is split to fit (900); 0 is no limit. A single
    /// item that does not fit raises <see cref="ArgumentException"/> before anything is sent.
    /// </summary>
    public int MaxRequestBytes { get; init; } = 900;

    /// <summary>
    /// How many of the requests of a larger read may be on their way at once (8). 1 waits for each reply before the next
    /// request, as writes always do.
    /// </summary>
    public int MaxParallelRequests { get; init; } = 8;

    /// <summary>
    /// Whether a read that finds the connection lost connects again and runs once more (no). A write is never repeated,
    /// as the lost one may have reached the PLC; nor is a read that timed out, but the next one connects again. While
    /// subscriptions or block watches depend on the session, a read raises
    /// <see cref="S7CommPlusConnectionLostException"/> instead: call <see cref="S7CommPlusClient.ReconnectAsync"/> and
    /// <see cref="S7CommPlusClient.ResubscribeAsync"/>.
    /// </summary>
    public bool AutoReconnect { get; init; }

    /// <summary>The least time between two reconnects that <see cref="AutoReconnect"/> makes (1 s).</summary>
    public TimeSpan AutoReconnectMinInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Whether an unknown tag name, or a tag that fails to read, checks if the PLC program changed and, if so, browses
    /// again and tries once more (no); at most every 10 s. A write to an address that changed is not noticed: call
    /// <see cref="S7CommPlusClient.RefreshTagsIfProgramChangedAsync"/> before writing after a download.
    /// </summary>
    public bool AutoRefreshTags { get; init; }

    /// <summary>A fixed key2 for the SessionKey blob, so that a test emulator knows the session key.</summary>
    internal byte[]? SessionKeyKey2ForTesting { get; init; }

    internal void Validate() {
        if (Port is < 1 or > 65535) {
            throw new ArgumentException("Port must be from 1 to 65535");
        }
        CheckTimeout(ConnectTimeout, nameof(ConnectTimeout));
        CheckTimeout(RequestTimeout, nameof(RequestTimeout));
        CheckTimeout(BrowseTimeout, nameof(BrowseTimeout));
        CheckTimeout(SessionKeyRenewalInterval, nameof(SessionKeyRenewalInterval));
        if (MaxItemsPerRequest < 0 || MaxRequestBytes < 0) {
            throw new ArgumentException("MaxItemsPerRequest and MaxRequestBytes must be 0 (no limit) or more");
        }
        if (MaxParallelRequests < 1) {
            throw new ArgumentException("MaxParallelRequests must be 1 or more");
        }
        if (AutoReconnectMinInterval < TimeSpan.Zero) {
            throw new ArgumentException("AutoReconnectMinInterval must be 0 or more");
        }
        if (!string.IsNullOrEmpty(Username) && Tls == null) {
            throw new ArgumentException("A user name login needs TLS");
        }
        Tls?.Validate();
    }

    private static void CheckTimeout(TimeSpan value, string name) {
        // CancellationTokenSource and Task.Delay take no more.
        if (value != Timeout.InfiniteTimeSpan && (value <= TimeSpan.Zero || value.TotalMilliseconds > int.MaxValue)) {
            throw new ArgumentException(name + " must be more than 0 and at most 24 days, or Timeout.InfiniteTimeSpan");
        }
    }
}

/// <summary>What an S7CommPlus client says it is when it connects.</summary>
public enum ConnectionType {
    /// <summary>An HMI (<c>SIMATIC-ROOT-HMI</c>).</summary>
    Hmi,

    /// <summary>An engineering station (<c>SIMATIC-ROOT-ES</c>).</summary>
    EngineeringStation,

    /// <summary>A programming device (<c>SIMATIC-ROOT-PG</c>).</summary>
    ProgrammingDevice,
}
