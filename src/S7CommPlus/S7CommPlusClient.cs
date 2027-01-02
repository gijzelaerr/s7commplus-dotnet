#nullable enable

using System.Globalization;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;

/// <summary>A client for the S7CommPlus protocol of S7-1200 and S7-1500 PLCs.</summary>
/// <example>
/// <code>
/// await using var client = new S7CommPlusClient("192.168.1.10");
/// await client.ConnectAsync();
/// byte[] data = await client.ReadDbAsync(1, 0, 4);
/// </code>
/// </example>
/// <remarks>
/// <para>
/// A client holds one session, and any number of tasks may use it at the same time: the PLC gets one request after the
/// other. Canceling a call before its request goes out does nothing; canceling it, or letting it time out, while the PLC
/// has the request closes the session. A wait for a notification can be canceled freely.
/// </para>
/// <para>
/// Methods raise an <see cref="S7CommPlusException"/> when the connection or the PLC fails, an
/// <see cref="ArgumentException"/> for a bad argument and an <see cref="InvalidOperationException"/> before
/// <see cref="ConnectAsync"/>.
/// </para>
/// <para>
/// This is an unofficial implementation: test it only against an isolated, non-safety-critical controller.
/// </para>
/// </remarks>
public sealed partial class S7CommPlusClient : IAsyncDisposable {
    private static readonly Logger LOG = Logger.GetLogger(typeof(S7CommPlusClient));

    /// <summary>The ServerSession.Role bit of a secured session (TIA Portal captures; unverified on a live PLC).</summary>
    private const long ROLE_SECURED_BIT = 0x20000000L;

    private readonly S7CommPlusClientOptions options;

    /// <summary>Lets one task at a time replace the session.</summary>
    private readonly SemaphoreSlim sessionGate = new(1, 1);

    private readonly SubscriptionRouter router = new();
    private volatile Connection? connection;
    private volatile bool opened;
    private volatile bool disposed;
    private volatile int generation;
    private string? username;
    private string? password;
    private long? lastAutoReconnect;

    /// <summary>A client of the PLC at this host name or IP address; <see cref="ConnectAsync"/> opens the session.</summary>
    /// <exception cref="ArgumentException">The options contradict each other or are out of range.</exception>
    public S7CommPlusClient(string host, S7CommPlusClientOptions? options = null) {
        ArgumentException.ThrowIfNullOrEmpty(host);
        Host = host;
        this.options = options ?? new S7CommPlusClientOptions();
        this.options.Validate();
        username = this.options.Username;
        password = this.options.Password;
    }

    /// <summary>The host name or IP address of the PLC.</summary>
    public string Host { get; }

    // --- The session ---------------------------------------------------------------------------

    /// <summary>
    /// Opens a session and logs in with the password of the options, if any; it replaces a session that is open. When it
    /// fails, no session stays open.
    /// </summary>
    public Task ConnectAsync(CancellationToken cancellationToken = default) {
        return WithSessionGateAsync(async () => {
            opened = true;
            await DropSessionAsync(cancellationToken).ConfigureAwait(false);
            await OpenAsync(cancellationToken).ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <summary>
    /// Replaces the session with a new one, with the password that was last accepted. The data subscriptions wait for
    /// <see cref="ResubscribeAsync"/>; alarm subscriptions must be made again, and notifications of the gap are lost.
    /// After a failure it can be called again.
    /// </summary>
    public Task ReconnectAsync(CancellationToken cancellationToken = default) {
        return WithSessionGateAsync(() => {
            CheckOpened();
            return RebuildSessionAsync(cancellationToken);
        }, cancellationToken);
    }

    /// <summary>
    /// Ends the session, after the request in progress; when canceled it closes the connection at once. The client can
    /// connect again.
    /// </summary>
    public Task CloseAsync(CancellationToken cancellationToken = default) {
        return WithSessionGateAsync(() => {
            opened = false;
            return DropSessionAsync(cancellationToken);
        }, cancellationToken);
    }

    /// <summary>Ends the session for good.</summary>
    public async ValueTask DisposeAsync() {
        if (!disposed) {
            await CloseAsync().ConfigureAwait(false);
            disposed = true;
        }
    }

    private async Task WithSessionGateAsync(Func<Task> action, CancellationToken cancellationToken) {
        ObjectDisposedException.ThrowIf(disposed, this);
        await sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try {
            await action().ConfigureAwait(false);
        } finally {
            sessionGate.Release();
        }
    }

    /// <summary>Opens a session and logs in; the caller holds the session gate and has dropped the previous session.</summary>
    private async Task OpenAsync(CancellationToken cancellationToken) {
        Connection fresh = await OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        if (fresh.TlsActive && !string.IsNullOrEmpty(password)) {
            try {
                await fresh.AuthenticateAsync(password, username ?? "", cancellationToken).ConfigureAwait(false);
            } catch (Exception) {
                await fresh.CloseAsync(cancellationToken).ConfigureAwait(false);
                throw;
            }
        }
        router.BeginSession(fresh);
        connection = fresh;
    }

    /// <summary>
    /// Opens a session. When a V1 PLC names only the family of its public key, or none, each bundled key of the family is
    /// tried on a session of its own until the PLC accepts one.
    /// </summary>
    private async Task<Connection> OpenSessionAsync(CancellationToken cancellationToken) {
        KeyFamily family;
        try {
            return await OpenConnectionAsync(options.SessionKeyFingerprint, cancellationToken).ConfigureAwait(false);
        } catch (Connection.FamilyOnlyFingerprintException e) {
            family = e.Family;
        }
        List<string> candidates = PublicKeys.FingerprintsFor(family);
        Connection.CandidateRejectedException? rejected = null;
        foreach (string candidate in candidates) {
            try {
                return await OpenConnectionAsync(candidate, cancellationToken).ConfigureAwait(false);
            } catch (Connection.CandidateRejectedException e) {
                rejected = e; // try the next key
            }
        }
        throw new S7CommPlusException(J.Format("PLC rejected all %d bundled SessionKey candidates for public-key family %02X",
                candidates.Count, family.id), rejected);
    }

    private async Task<Connection> OpenConnectionAsync(string? keyCandidate, CancellationToken cancellationToken) {
        Connection fresh = new Connection(Host, options);
        await fresh.ConnectAsync(options.Tls == null ? password : null, keyCandidate, cancellationToken).ConfigureAwait(false);
        return fresh;
    }

    private async Task DropSessionAsync(CancellationToken cancellationToken) {
        Connection? old = connection;
        connection = null;
        InvalidateTags();
        router.EndSession();
        if (old != null) {
            await old.CloseAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task RebuildSessionAsync(CancellationToken cancellationToken) {
        await DropSessionAsync(cancellationToken).ConfigureAwait(false);
        await OpenAsync(cancellationToken).ConfigureAwait(false);
        generation++;
    }

    private void CheckOpened() {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!opened) {
            throw new InvalidOperationException("The client is not connected; call ConnectAsync first");
        }
    }

    private Connection Session() {
        CheckOpened();
        return connection is { Connected: true } current ? current
                : throw new S7CommPlusConnectionLostException("Connection lost");
    }

    /// <summary>
    /// Runs a read, and once more on a new session when it found the connection lost and auto-reconnect is on. Only public
    /// methods call this, so that a read made of others retries as a whole.
    /// </summary>
    private async Task<T> RetryingAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken cancellationToken) {
        int started = generation;
        try {
            return await CheckedAsync(read, cancellationToken).ConfigureAwait(false);
        } catch (S7CommPlusConnectionLostException e) when (options.AutoReconnect) {
            if (!await RecoverAsync(started, e, cancellationToken).ConfigureAwait(false)) {
                throw;
            }
        }
        LOG.Info("Retrying the read on the new session");
        return await CheckedAsync(read, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs an operation, and reports a reply it cannot decode as a failure of the PLC.</summary>
    private static async Task<T> CheckedAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken) {
        try {
            return await operation(cancellationToken).ConfigureAwait(false);
        } catch (DecodeException e) {
            throw new S7CommPlusException("Malformed reply: " + e.Message, e);
        }
    }

    /// <summary>Whether to run a read again after it found the connection lost; reconnects if needed.</summary>
    private async Task<bool> RecoverAsync(int started, S7CommPlusConnectionLostException lost, CancellationToken cancellationToken) {
        await sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try {
            if (generation != started) {
                return true; // another call rebuilt the session already
            }
            if (!opened) {
                return false;
            }
            if (router.HasSubscriptions) {
                throw new S7CommPlusConnectionLostException("Connection lost while subscriptions or block watches depend on the "
                        + "session; auto-reconnect does not rebuild it silently. Call ReconnectAsync, then ResubscribeAsync (or "
                        + "ForgetLostSubscriptions) and make alarm subscriptions and block watches again.", lost);
            }
            if (lastAutoReconnect is long last
                    && Environment.TickCount64 - last < options.AutoReconnectMinInterval.TotalMilliseconds) {
                LOG.Fine("Connection lost; the last automatic reconnect was too recent to try again");
                return false;
            }
            LOG.Info("Connection lost (" + lost.Message + "); reconnecting");
            try {
                await RebuildSessionAsync(cancellationToken).ConfigureAwait(false);
            } finally {
                lastAutoReconnect = Environment.TickCount64;
            }
            return true;
        } finally {
            sessionGate.Release();
        }
    }

    /// <summary>
    /// Logs in on an open TLS session, with an access-level password or, on a PLC with user management, a user name and
    /// password. <see cref="ReconnectAsync"/> then uses them too. Without TLS, give the password in the options.
    /// </summary>
    /// <exception cref="S7CommPlusAuthenticationException">The PLC refused the password.</exception>
    public async Task AuthenticateAsync(string password, string? username = null, CancellationToken cancellationToken = default) {
        ArgumentException.ThrowIfNullOrEmpty(password);
        if (await CheckedAsync(token => Session().AuthenticateAsync(password, username ?? "", token), cancellationToken)
                .ConfigureAwait(false)) {
            this.password = password;
            this.username = username;
        }
    }

    // --- What the session is -------------------------------------------------------------------

    /// <summary>Whether a session is open and its connection is up, as far as the last request could tell.</summary>
    public bool IsConnected => connection is { Connected: true };

    /// <summary>How many times the client reconnected. A change tells that the session was replaced.</summary>
    public int ConnectionGeneration => generation;

    /// <summary>The id the PLC gave the session, or 0 without one.</summary>
    public uint SessionId => (uint) (connection?.SessionId ?? 0);

    /// <summary>The protocol version of the session (1, 2 or 3), or 0 without one.</summary>
    public int ProtocolVersion => connection?.ProtocolVersion ?? 0;

    /// <summary>Whether the session runs over TLS.</summary>
    public bool IsTlsActive => connection is { TlsActive: true };

    /// <summary>
    /// Whether the PLC called the session secured. This was seen in TIA Portal captures and not verified on a PLC.
    /// </summary>
    public bool IsSecuredSession => ((connection?.CreateObjectReply?.ServerSessionRole ?? 0) & ROLE_SECURED_BIT) != 0;

    /// <summary>The roles the PLC gave the session, a bit field that is not decoded; null when it sent none.</summary>
    public long? SessionRoles => connection?.CreateObjectReply?.ServerSessionRoles;

    /// <summary>The OMS versions the session negotiated, or null when the PLC sent none.</summary>
    public OmsVersion? OmsVersion => connection?.ServerSessionVersion is byte[] version
            && Legitimation.SessionOmsVersion(version) is long[] oms ? new OmsVersion(oms[0], oms.Length > 1 ? oms[1] : null) : null;

    /// <summary>The order number, firmware and name of the CPU, from the connect; null when the PLC did not send them.</summary>
    public DeviceInfo? DeviceInfo => connection?.DeviceString is string device ? DeviceInfo.Parse(device) : null;

    /// <summary>What a password must still unlock on the PLC, or null when it did not say.</summary>
    public ProtectionLevel? ProtectionLevel => (ProtectionLevel?) connection?.ProtectionLevel;

    /// <summary>
    /// The SHA-256 fingerprint of the certificate the PLC presented, in hexadecimal, for
    /// <see cref="TlsOptions.CertificateFingerprint"/>; null without TLS.
    /// </summary>
    public string? CertificateFingerprint => connection?.PeerCertificateFingerprint is byte[] digest ? Convert.ToHexString(digest) : null;

    /// <summary>The public key of the V1 SessionKey in use, or null when the session has none.</summary>
    public string? SessionKeyFingerprint => connection?.SessionKeyFingerprint;

    /// <summary>The session, for tests.</summary>
    internal Connection InnerConnection => Session();

    private static DateTimeOffset? FromUnixNanoseconds(long? nanoseconds) {
        return nanoseconds is null or 0 ? null : DateTimeOffset.UnixEpoch.AddTicks((long) ((ulong) nanoseconds.Value / 100));
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Loads the zlib preset dictionaries that <see cref="GetCommentsAsync"/> and block headers need from a folder with the
    /// XML files of S7CommPlusDriver, and returns how many it found. The package <c>S7CommPlus.ZlibDictionaries</c> needs no
    /// call.
    /// </summary>
    /// <exception cref="InvalidDataException">A file does not match the checksum in its name.</exception>
    public static int LoadZlibDictionaries(string folder) => Blobs.LoadDictionaries(folder);
}
