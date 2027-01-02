#nullable enable

using S7CommPlus.V1SessionKey;

namespace S7CommPlus;

/// <summary>
/// An S7CommPlus session: session setup, request sequencing and reply matching, as s7commplus
/// <c>connection.py</c> and <c>_session_core.py</c> run them.
///
/// The connection sequence: COTP connect, InitSSL and TLS (only with TLS), CreateObject (a V1
/// frame), then the SessionSetup that echoes the ServerSessionVersion (a V2 frame). Over TLS, data
/// requests use V2 frames and carry IntegrityIds; without TLS they use the frame version of the
/// CreateObject reply.
///
/// A V1 PLC without TLS that sends a SessionKey challenge (S7-1200 before FW V4.3, S7-1500
/// before FW V2.9) gets a SecurityKey blob in the SessionSetup. Once it accepts it, every request
/// travels in a V3 frame sealed with HMAC-SHA256 under the session key and carries an IntegrityId;
/// a password is then sent with the V1 legitimation, and the key is renewed every 25 minutes.
/// </summary>
/// <remarks>
/// The gate lets one request at a time use the link. A failed, late or canceled request closes the link: where the next
/// reply starts in the stream, or whether one still comes, is then unknown.
/// </remarks>
internal sealed class Connection {
    private static readonly Logger LOG = Logger.GetLogger(typeof(Connection));
    internal const int MAX_STALE_RESPONSES = 16;
    internal const int MAX_QUEUED_NOTIFICATIONS = 1024;
    /// <summary>How long <see cref="CloseAsync"/> waits for the PLC to answer that the session ended.</summary>
    private static readonly TimeSpan GOODBYE_TIMEOUT = TimeSpan.FromSeconds(1);

    private readonly string host;
    private readonly S7CommPlusClientOptions options;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly CancellationTokenSource closing = new();
    private readonly AsyncSignal queued = new();
    private readonly LinkedList<byte[]> notifications = new();
    private volatile Link? link;
    private volatile bool ready;
    private volatile S7CommPlusException? renewalFailure;
    private FrameReader? reader;
    private int sequence;
    private bool withIntegrityId;
    private long integrityIdRead;
    private long integrityIdWrite;
    private byte[]? omsSecret;
    private int lastResponseFunction;
    private byte[]? lastRawPayload;
    private byte[]? sessionKey;
    private KeyFamily keyFamily = KeyFamily.S7_1500;
    private byte[]? keyPublicKey;
    private string? sessionKeyFingerprint;
    private bool preLegitimized;
    /// <summary>An S7-1500 order number in the device string (s7commplus <c>_S7_1500_ORDER_NUMBER</c>).</summary>
    private static readonly System.Text.RegularExpressions.Regex S7_1500_ORDER_NUMBER = new("(?:^|;)\\s*(?:6ES7|6AG1) 51\\d-");

    /// <summary>A connection that <see cref="ConnectAsync"/> opens; nothing is sent yet.</summary>
    internal Connection(string host, S7CommPlusClientOptions options) {
        this.host = host;
        this.options = options;
    }

    /// <summary>The PLC advertised only its key family; a bundled key of it must be tried on a fresh session.</summary>
    internal sealed class FamilyOnlyFingerprintException : S7CommPlusException {
        internal FamilyOnlyFingerprintException(KeyFamily family)
                : base(J.Format("PLC advertised only its public-key family %02X", family.id)) {
            Family = family;
        }

        /// <summary>The public-key family the PLC advertised.</summary>
        internal KeyFamily Family { get; }
    }

    /// <summary>The PLC refused the session with a SessionKey candidate key.</summary>
    internal sealed class CandidateRejectedException : S7CommPlusException {

        internal CandidateRejectedException(string message, Exception? cause) : base(message, cause) {
        }
    }

    /// <summary>Whether the session is set up and its link is up.</summary>
    internal bool Connected => ready && link is { Connected: true };

    /// <summary>The session id the PLC assigned in its CreateObject reply.</summary>
    internal long SessionId { get; private set; }

    /// <summary>The object id under which this session creates subscriptions.</summary>
    internal long SubscriptionContainerId { get; private set; }

    /// <summary>The negotiated S7CommPlus protocol version: 1, 2 or 3.</summary>
    internal int ProtocolVersion { get; private set; }

    /// <summary>Whether the session runs over TLS.</summary>
    internal bool TlsActive { get; private set; }

    /// <summary>Whether the session runs with a V1 SessionKey (V3 frames sealed with HMAC-SHA256).</summary>
    internal bool SessionKeyActive => sessionKey != null;

    /// <summary>The public key of the SessionKey in use (<c>FF:HHHHHHHHHHHHHHHH</c>), or null without one.</summary>
    internal string? SessionKeyFingerprint => sessionKey == null ? null : sessionKeyFingerprint;

    /// <summary>The SessionKey's key family, or null without a SessionKey.</summary>
    internal KeyFamily? SessionKeyFamily => sessionKey == null ? null : keyFamily;

    /// <summary>SHA-256 of the TLS certificate the PLC presented (32 bytes), or null without TLS.</summary>
    internal byte[]? PeerCertificateFingerprint { get; private set; }

    /// <summary>The effective protection level read after the setup, or null if the PLC reported none.</summary>
    internal long? ProtectionLevel { get; private set; }

    /// <summary>The ServerSessionVersion value the PLC sent in its CreateObject reply.</summary>
    internal byte[]? ServerSessionVersion { get; private set; }

    /// <summary>What the CreateObject reply carried.</summary>
    internal CreateObjectReply? CreateObjectReply { get; private set; }

    /// <summary>The device string of the ServerSessionVersion (order number and firmware), or null.</summary>
    internal string? DeviceString => ServerSessionVersion == null ? null : Legitimation.SessionVersionString(ServerSessionVersion);

    /// <summary>
    /// The ObjectQualifier layout data requests (and data and alarm subscription deletes) use: V2 on
    /// a V1 SessionKey session, else the negotiated protocol version (s7commplus
    /// <c>object_qualifier_version</c> with its default V1 SessionKey profile, and
    /// <c>write_delete_qualifier_version</c>). A CPU 1512SP F-1 PN FW V1.8.4 resets the
    /// connection on a V1-layout GetMultiVariables and accepts the V2 one.
    /// </summary>
    internal int QualifierVersion => SelectQualifierVersion(ProtocolVersion, sessionKey != null);

    internal static int SelectQualifierVersion(int version, bool sessionKeyActive) {
        return sessionKeyActive && version == Protocol.V1 ? Protocol.V2 : version;
    }

    /// <summary>Runs one step of the exchange, which must finish within <paramref name="timeout"/>.</summary>
    private static async Task<T> WithinAsync<T>(TimeSpan timeout, string what, Func<CancellationToken, Task<T>> step,
            CancellationToken cancellationToken) {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try {
            return await step(limit.Token).ConfigureAwait(false);
        } catch (OperationCanceledException) {
            cancellationToken.ThrowIfCancellationRequested();
            throw new S7CommPlusTimeoutException(what + " timed out");
        }
    }

    /// <summary>
    /// Opens the session, once. A V1 SessionKey session legitimates with <paramref name="password"/>; a TLS session
    /// does so with <see cref="AuthenticateAsync"/>.
    /// </summary>
    internal async Task ConnectAsync(string? password, string? keyCandidate, CancellationToken cancellationToken) {
        try {
            await OpenLinkAsync(cancellationToken).ConfigureAwait(false);
            await WithinAsync(options.ConnectTimeout, "Session setup", CreateSessionAsync, cancellationToken).ConfigureAwait(false);
            string? overrideValue = ResolveFingerprint(CreateObjectReply!.PublicKeyFingerprint, keyCandidate);
            if (overrideValue == null && UnadvertisedKeyFamily() is KeyFamily family) {
                throw new FamilyOnlyFingerprintException(family);
            }
            if (TlsActive) {
                ProtocolVersion = Protocol.V2;
            }
            if (ServerSessionVersion == null) {
                throw new S7CommPlusException(
                        "PLC did not provide a usable ServerSessionVersion attribute; S7CommPlus session setup cannot continue");
            }
            bool accepted;
            try {
                accepted = await WithinAsync(options.RequestTimeout, "Session setup", limit => SetupSessionAsync(overrideValue, !string.IsNullOrEmpty(password), limit),
                        cancellationToken).ConfigureAwait(false);
            } catch (S7CommPlusException e) when (overrideValue != null) {
                throw new CandidateRejectedException("Session failed while trying SessionKey candidate " + overrideValue, e);
            }
            if (!accepted) {
                if (overrideValue != null) {
                    throw new CandidateRejectedException("PLC rejected SessionKey candidate " + overrideValue, null);
                }
                throw new S7CommPlusException("S7CommPlus session setup was rejected by the PLC");
            }
            ready = true;
            if (ProtocolVersion == Protocol.V2) {
                if (!TlsActive) {
                    throw new S7CommPlusException("PLC reports V2 protocol but TLS is not active. V2 requires TLS.");
                }
                withIntegrityId = true;
                integrityIdRead = 0;
                integrityIdWrite = 0;
            } else if (ProtocolVersion >= Protocol.V3 && !TlsActive) {
                LOG.Warning("PLC reports V3 protocol but TLS is not enabled. Connection may not work without TLS.");
            }
            password ??= "";
            if (sessionKey != null) {
                if (keyFamily != KeyFamily.S7_1200) {
                    await ActivateSessionAsync(cancellationToken).ConfigureAwait(false);
                } else {
                    LOG.Fine("Skipping the address-323 session activation for an S7-1200 key");
                }
                bool legitimate = password.Length != 0 && !preLegitimized;
                if (password.Length != 0 && preLegitimized) {
                    LOG.Info("PLC reports the session as already legitimized; the password is not used");
                }
                if (legitimate) {
                    await V1LegitimationAsync(password, cancellationToken).ConfigureAwait(false);
                }
                if (keyFamily == KeyFamily.S7_1200) {
                    // An S7-1200 expects both counters one further on (only the read counter after a
                    // password legitimation): s7commplus _skip_integrity_ids_after_legitimation.
                    integrityIdRead = (integrityIdRead + 1) & 0xffffffffL;
                    if (!legitimate) {
                        integrityIdWrite = (integrityIdWrite + 1) & 0xffffffffL;
                    }
                }
            }
            ProtectionLevel = await ReadProtectionLevelAsync(cancellationToken).ConfigureAwait(false);
            if (password.Length != 0 && preLegitimized && ProtectionLevel > 1) {
                LOG.Warning("PLC reported the session as already legitimized, so the password was not sent, but it "
                        + "restricts access (protection level " + ProtectionLevel + ")");
            }
            StartRenewal();
        } catch (Exception) {
            await CloseAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Opens the TCP and COTP connection and, with TLS options, runs InitSSL and the TLS handshake.</summary>
    private async Task OpenLinkAsync(CancellationToken cancellationToken) {
        IsoTcpTransport transport = new IsoTcpTransport(host, options.Port, options.ConnectionType);
        link = new PlainLink(transport);
        reader = new FrameReader(link);
        await WithinAsync(options.ConnectTimeout, "Connect to " + host + ":" + options.Port, async limit => {
            await transport.ConnectAsync(limit).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        if (options.Tls == null) {
            return;
        }
        await WithinAsync(options.ConnectTimeout, "InitSSL", InitSslAsync, cancellationToken).ConfigureAwait(false);
        SecureLink tls = await WithinAsync(options.ConnectTimeout, "TLS handshake",
                limit => TlsLink.StartAsync(transport, host, options.Tls, limit), cancellationToken).ConfigureAwait(false);
        link = tls;
        reader = new FrameReader(tls);
        TlsActive = true;
        omsSecret = tls.OmsSecret;
        PeerCertificateFingerprint = tls.PeerFingerprint;
    }

    /// <summary>
    /// The key candidate to use, given what the PLC advertised: null when it advertised a whole
    /// fingerprint (that wins), the override when it advertised none, and the override when it
    /// advertised only a family the override belongs to (s7commplus <c>_resolve_session_key_fingerprint</c>).
    /// </summary>
    internal static string? ResolveFingerprint(string? advertised, string? overrideValue) {
        if (advertised == null) {
            return overrideValue;
        }
        if (advertised.Contains(":")) {
            return null;
        }
        KeyFamily family;
        try {
            family = PublicKeys.ParseFamily(advertised);
        } catch (ArgumentException e) {
            throw new S7CommPlusException(e.Message, e);
        }
        if (overrideValue == null) {
            throw new FamilyOnlyFingerprintException(family);
        }
        if (PublicKeys.Parse(overrideValue).Family != family) {
            throw new S7CommPlusException(J.Format("SessionKey candidate %s does not belong to PLC family %02X", overrideValue,
                    family.id));
        }
        return overrideValue;
    }

    /// <summary>
    /// The family to probe when the PLC sends a challenge but no key id: an S7-1500 (a CPU 1512SP
    /// F-1 PN on FW V1.8.4 does, and accepts the S7-1500 key TIA Portal sends; s7commplus
    /// <c>_unadvertised_key_family</c>) or an S7-1200 (a CPU 1215C on FW V4.0; see <see cref="BlobKeySigns"/>).
    /// </summary>
    private KeyFamily? UnadvertisedKeyFamily() {
        if (TlsActive || CreateObjectReply!.PublicKeyFingerprint != null || CreateObjectReply.SessionChallenge == null
                || ServerSessionVersion == null) {
            return null;
        }
        string? device = DeviceString;
        if (device == null) {
            return null;
        }
        if (S7_1500_ORDER_NUMBER.IsMatch(device)) {
            return KeyFamily.S7_1500;
        }
        return Alarms.S7_1200_ORDER_NUMBER.IsMatch(device) ? KeyFamily.S7_1200 : null;
    }

    /// <summary>
    /// Whether the key inside the SecurityKey blob signs the V3 frames, not the one derived from it: on
    /// an S7-1200 that advertises no key. A CPU 1215C (6ES7 215-1HG40-0XB0) on FW V4.0 resets the
    /// connection on the derived key (gijzelaerr/s7commplus-python#335); the only CPU seen to do so.
    /// </summary>
    private bool BlobKeySigns() {
        return UnadvertisedKeyFamily() == KeyFamily.S7_1200;
    }

    private SessionKey.Handshake Authenticate(byte[] challenge, string fingerprint) {
        byte[]? key2 = options.SessionKeyKey2ForTesting;
        return BlobKeySigns() ? SessionKey.AuthenticateBlobKey(challenge, fingerprint, key2)
                : SessionKey.Authenticate(challenge, fingerprint, key2);
    }

    private int NextSequence() {
        int value = sequence;
        sequence = (sequence + 1) & 0xffff;
        return value;
    }

    internal static byte[] Frame(int version, byte[] data) {
        return new ByteWriter().U8(Protocol.PROTOCOL_ID).U8(version).U16(data.Length).Bytes(data)
                .U8(Protocol.PROTOCOL_ID).U8(version).U16(0).ToByteArray();
    }

    internal static byte[] RequestHeader(int function, int sequence, long sessionId, int transportFlags) {
        return new ByteWriter().U8(Protocol.OPCODE_REQUEST).U16(0).U16(function).U16(0).U16(sequence).U32(sessionId)
                .U8(transportFlags).ToByteArray();
    }

    private async Task<bool> InitSslAsync(CancellationToken cancellationToken) {
        int seq = NextSequence();
        byte[] request = ByteWriter.Concat(RequestHeader(Protocol.Function.INIT_SSL, seq, 0, 0x30), new byte[4]);
        await link!.SendAsync(Frame(Protocol.V1, request), cancellationToken).ConfigureAwait(false);
        // Real PLCs answer a session without TLS with ERROR2, the emulator with INIT_SSL: not checked.
        FrameReader.Message reply = await reader!.ReadAsync(null, cancellationToken).ConfigureAwait(false);
        if (reply.Data.Length < 10) {
            throw new S7CommPlusException("InitSSL response too short");
        }
        return true;
    }

    private async Task<bool> CreateSessionAsync(CancellationToken cancellationToken) {
        int seq = NextSequence();
        byte[] request = ByteWriter.Concat(RequestHeader(Protocol.Function.CREATE_OBJECT, seq,
                Protocol.Ids.OBJECT_NULL_SERVER_SESSION, 0x36), Requests.CreateObjectPayload(options.SessionRole));
        await link!.SendAsync(Frame(Protocol.V1, request), cancellationToken).ConfigureAwait(false);
        FrameReader.Message reply = await reader!.ReadAsync(null, cancellationToken).ConfigureAwait(false);
        byte[] data = reply.Data;
        if (data.Length < 10) {
            throw new S7CommPlusException("CreateObject response too short");
        }
        try {
            CreateObjectReply = S7CommPlus.CreateObjectReply.Decode(J.CopyOfRange(data, 10, data.Length));
        } catch (DecodeException e) {
            throw new S7CommPlusException("Malformed CreateObject response: " + e.Message, e);
        }
        if (CreateObjectReply.ObjectIds.IsEmpty()) {
            throw new S7CommPlusException("CreateObject response carries no session id (return value "
                    + ReturnValue.Of(CreateObjectReply.ReturnValue) + ")");
        }
        List<long> ids = CreateObjectReply.ObjectIds;
        SessionId = ids.Get(0);
        SubscriptionContainerId = ids.Size() > 1 ? ids.Get(1) : 0;
        ProtocolVersion = reply.Version;
        ServerSessionVersion = CreateObjectReply.ServerSessionVersion;
        long createReturn = CreateObjectReply.ReturnValue;
        preLegitimized = createReturn != 0 && ReturnValue.Of(createReturn).Code == ReturnValue.SESSION_PRE_LEGITIMIZED;
        if (ServerSessionVersion == null && ReturnValue.Of(CreateObjectReply.ReturnValue).Failed) {
            throw new S7CommPlusException("PLC refused the session: return value "
                    + ReturnValue.Of(CreateObjectReply.ReturnValue));
        }
        LOG.Fine(() => J.Format("Session created: id=0x%08X version=V%d", SessionId, ProtocolVersion));
        return true;
    }

    /// <summary>
    /// The SessionKey handshake for this session, or null: only V1 sessions without TLS whose
    /// CreateObject reply carried a challenge, with a key to use (s7commplus <c>_try_session_key_auth</c>).
    /// </summary>
    private SessionKey.Handshake? SessionKeyHandshake(string? overrideValue) {
        byte[]? challenge = CreateObjectReply!.SessionChallenge;
        if (TlsActive || ProtocolVersion != Protocol.V1 || challenge == null) {
            return null;
        }
        string? fingerprint = overrideValue ?? CreateObjectReply.PublicKeyFingerprint;
        if (fingerprint == null) {
            return null;
        }
        if (PublicKeys.Get(fingerprint) == null) {
            LOG.Info("SessionKey auth: no bundled public key for " + fingerprint);
            return null;
        }
        SessionKey.Handshake handshake = Authenticate(challenge, fingerprint);
        sessionKeyFingerprint = fingerprint;
        keyPublicKey = handshake.PublicKey;
        keyFamily = handshake.Family;
        return handshake;
    }

    private static byte[] SecurityKey(SessionKey.Handshake handshake) {
        return Requests.SecurityKeyStruct(SessionKey.KeyId(handshake.PublicKey), SessionKey.PublicKeyFlags(handshake.Family),
                SessionKey.KeyId(handshake.SessionKey), SessionKey.SymmetricKeyFlags(handshake.Family), handshake.Blob);
    }

    private async Task<bool> SetupSessionAsync(string? overrideValue, bool legitimates, CancellationToken cancellationToken) {
        SessionKey.Handshake? handshake;
        try {
            handshake = SessionKeyHandshake(overrideValue);
        } catch (ArgumentException e) {
            LOG.Warning("SessionKey auth failed: " + e.Message);
            handshake = null;
        }
        byte[] version = ServerSessionVersion!;
        if (handshake != null && handshake.Family == KeyFamily.PLCSIM) {
            version = Requests.PatchPlcsimSessionVersion(version);
        } else if (handshake != null && legitimates) {
            // Newer firmware refuses a password unless the echo carries a legacy SystemOMS.
            version = Requests.LegacySystemOmsEcho(version);
        }
        // TIA Portal sends the V2 qualifier when the blob's key signs; that CPU is only tested with it.
        int qualifierVersion = handshake != null && BlobKeySigns() ? Protocol.V2 : ProtocolVersion;
        int seq = NextSequence();
        byte[] request = ByteWriter.Concat(RequestHeader(Protocol.Function.SET_MULTI_VARIABLES, seq, SessionId, 0x34),
                Requests.SessionSetupPayload(SessionId, version, qualifierVersion, handshake == null ? null : SecurityKey(handshake)));
        await link!.SendAsync(Frame(Protocol.V2, request), cancellationToken).ConfigureAwait(false);
        byte[] payload = await ReceiveReplyAsync(Protocol.Function.SET_MULTI_VARIABLES, seq, cancellationToken).ConfigureAwait(false);
        if (payload.Length == 0) {
            return false;
        }
        try {
            long returnValue = Vlq.DecodeUInt64(payload, 0).Value;
            if (returnValue != 0) {
                LOG.Warning("SetupSession: PLC returned " + ReturnValue.Of(returnValue));
                return false;
            }
        } catch (DecodeException e) {
            throw new S7CommPlusException("Malformed SetupSession response", e);
        }
        if (handshake != null) {
            sessionKey = handshake.SessionKey;
            withIntegrityId = true;
            integrityIdRead = 0;
            integrityIdWrite = 0;
            LOG.Info("SecurityKey accepted by PLC, IntegrityId tracking enabled");
        }
        return true;
    }

    /// <summary>The address-323 SetVariable that activates a SessionKey session (not sent to an S7-1200).</summary>
    private async Task ActivateSessionAsync(CancellationToken cancellationToken) {
        int keyQualifier = sequence;
        await SendLockedAsync(Protocol.Function.SET_VARIABLE, Requests.SessionActivatePayload(SessionId, keyQualifier), 3,
                cancellationToken).ConfigureAwait(false);
        if (lastResponseFunction == Protocol.Function.ERROR) {
            LOG.Warning("Session activation answered with the generic error function");
            return;
        }
        if (keyFamily == KeyFamily.S7_1500) {
            // The next write-class IntegrityId follows the activation's key qualifier: TIA Portal and a
            // WinCC panel activate with 4 and write with 5.
            integrityIdWrite = (keyQualifier + 1) & 0xffffffffL;
        }
    }

    /// <summary>
    /// The password legitimation of a V1 SessionKey session: read the challenge (address 303),
    /// answer it with the blob for the key family (address 1846), as HarpoS7's proof of concept does.
    /// </summary>
    private async Task V1LegitimationAsync(string password, CancellationToken cancellationToken) {
        bool s71200 = keyFamily == KeyFamily.S7_1200;
        byte[] challenge = DecodeChallenge(await SendLockedAsync(Protocol.Function.GET_VAR_SUBSTREAMED,
                Requests.V1GetVarSubstreamedPayload(s71200, SessionId, Protocol.Ids.SERVER_SESSION_REQUEST, sequence), s71200 ? 3 : 4,
                cancellationToken).ConfigureAwait(false));
        if (challenge.Length != 20) {
            throw new S7CommPlusException("Post-auth legitimation failed: expected a 20-byte challenge");
        }
        byte[] blob = SessionKey.LegitimationBlob(challenge, keyPublicKey!, keyFamily, sessionKey!, password);
        byte[] response = await SendLockedAsync(Protocol.Function.SET_VAR_SUBSTREAMED,
                Requests.V1LegitimationPayload(SessionId, blob), 4, cancellationToken).ConfigureAwait(false);
        CheckV1LegitimationReply(response, lastRawPayload);
        LOG.Info("Post-auth legitimation completed");
    }

    private static byte[] DecodeChallenge(byte[] reply) {
        try {
            return Legitimation.DecodeChallenge(reply);
        } catch (DecodeException e) {
            throw new S7CommPlusException("Malformed GetVarSubStreamed response: " + e.Message, e);
        }
    }

    private static bool LegitimationRejectedCode(long code) {
        return code == ReturnValue.SERVICE_SESSION_DELEGITIMATED || code == ReturnValue.SERVICE_SESSION_DELEGITIMATED_LEGACY;
    }

    /// <summary>s7commplus <c>_check_v1_legitimation_response</c>: the reply as received and with its leading IntegrityId removed.</summary>
    internal static void CheckV1LegitimationReply(byte[] payload, byte[]? rawPayload) {
        long? payloadSigned = null;
        long payloadValue = 0;
        foreach (byte[]? candidate in new[] {rawPayload, payload}) {
            if (candidate == null || candidate.Length == 0) {
                continue;
            }
            long value;
            try {
                value = Vlq.DecodeUInt64(candidate, 0).Value;
            } catch (DecodeException) {
                continue;
            }
            if (candidate == payload) {
                payloadSigned = value;
                payloadValue = value;
            }
            ReturnValue decoded = ReturnValue.Of(value);
            if (decoded.Source == ReturnValue.SOURCE_OMS && decoded.Generic == ReturnValue.GENERIC_SESSION_DELEGITIMATED
                    && LegitimationRejectedCode(decoded.Code)) {
                throw new S7CommPlusAuthenticationException(
                        J.Format("Post-auth legitimation rejected by PLC (wrong password): return_value=0x%X", value));
            }
            if (value < 0) {
                if (LegitimationRejectedCode((short) value)) {
                    throw new S7CommPlusAuthenticationException(
                            J.Format("Post-auth legitimation rejected by PLC (wrong password): return_value=0x%X", value));
                }
                throw new S7CommPlusException(J.Format("Post-auth legitimation rejected by PLC: return_value=0x%X", value));
            }
        }
        if (payloadSigned != null && LegitimationRejectedCode(payloadSigned.Value)) {
            throw new S7CommPlusAuthenticationException(
                    J.Format("Post-auth legitimation rejected by PLC (wrong password): return_value=0x%X", payloadValue));
        }
    }

    private void StartRenewal() {
        if (options.SessionKeyRenewalInterval == Timeout.InfiniteTimeSpan || sessionKey == null) {
            return;
        }
        if (keyFamily != KeyFamily.S7_1200 && keyFamily != KeyFamily.S7_1500) {
            LOG.Info("Automatic SessionKey renewal is not sent for key family " + keyFamily
                    + ", which refuses it; the PLC ends the session when the key expires, so reconnect before then");
            return;
        }
        _ = Task.Run(RenewPeriodicallyAsync);
    }

    private async Task RenewPeriodicallyAsync() {
        try {
            while (true) {
                await Task.Delay(options.SessionKeyRenewalInterval, closing.Token).ConfigureAwait(false);
                await RenewSessionKeyAsync(closing.Token).ConfigureAwait(false);
            }
        } catch (OperationCanceledException) when (closing.IsCancellationRequested) {
            // the session is closing
        } catch (Exception e) {
            renewalFailure = new S7CommPlusException("SessionKey renewal failed: " + e.Message, e);
            LOG.Warning("SessionKey renewal failed: " + e.Message);
            CloseLink();
        }
    }

    /// <summary>
    /// Renews the SessionKey while the old one is active: read a fresh challenge, write a new
    /// SecurityKey to address 1830, switch keys once the PLC accepts it (s7commplus
    /// <c>_renew_session_key_locked</c>).
    /// </summary>
    internal async Task RenewSessionKeyAsync(CancellationToken cancellationToken) {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try {
            if (sessionKey == null || sessionKeyFingerprint == null) {
                throw new S7CommPlusException("Legacy SessionKey renewal prerequisites are unavailable");
            }
            byte[] challenge = await ReadChallengeAsync(cancellationToken).ConfigureAwait(false);
            if (challenge.Length != 20) {
                throw new S7CommPlusException("SessionKey renewal returned an unexpected " + challenge.Length + "-byte challenge");
            }
            SessionKey.Handshake handshake = Authenticate(challenge, sessionKeyFingerprint);
            byte[] answer = await SendLockedAsync(Protocol.Function.SET_VARIABLE,
                    Requests.SetVariablePayload(SessionId, Protocol.Ids.SESSION_SETUP_LEGITIMATION, SecurityKey(handshake)), 4,
                    cancellationToken).ConfigureAwait(false);
            CheckSetVariableReply(answer, false);
            sessionKey = handshake.SessionKey;
            LOG.Info("Legacy SessionKey renewed");
        } finally {
            gate.Release();
        }
    }

    private async Task<byte[]> ReadChallengeAsync(CancellationToken cancellationToken) {
        return DecodeChallenge(await SendLockedAsync(Protocol.Function.GET_VAR_SUBSTREAMED,
                Requests.GetVarSubstreamedPayload(SessionId, Protocol.Ids.SERVER_SESSION_REQUEST), 4, cancellationToken)
                .ConfigureAwait(false));
    }

    private async Task<long?> ReadProtectionLevelAsync(CancellationToken cancellationToken) {
        try {
            return Legitimation.DecodeProtectionLevel(await SendLockedAsync(Protocol.Function.GET_VAR_SUBSTREAMED,
                    Requests.GetVarSubstreamedPayload(SessionId, Protocol.Ids.EFFECTIVE_PROTECTION_LEVEL), 4, cancellationToken)
                    .ConfigureAwait(false));
        } catch (Exception e) when (Connected && e is DecodeException or S7CommPlusException) {
            LOG.Warning("PLC did not report a protection level: " + e.Message);
            return null;
        }
    }

    /// <summary>
    /// Legitimates the session with a password (and a user name, on a controller with user
    /// management), as s7commplus <c>authenticate</c> does over TLS: the firmware picks the legacy
    /// or the new exchange, and the protection level read afterwards must have dropped. Returns whether the PLC accepted
    /// the password: false when it already granted full access, so that none was sent.
    /// </summary>
    internal async Task<bool> AuthenticateAsync(string password, string username, CancellationToken cancellationToken) {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try {
            if (!Connected) {
                throw new S7CommPlusConnectionLostException("Not connected");
            }
            if (!TlsActive) {
                throw new S7CommPlusException("A login after the connect needs TLS; without it, give the password in the options");
            }
            long? before = ProtectionLevel;
            if (before == null) {
                throw new S7CommPlusException("PLC does not report a protection level, so legitimation cannot be verified");
            }
            if (before <= 1) {
                LOG.Info("PLC already grants full access, legitimation is not required");
                return false;
            }
            Legitimation.Mode? mode = Legitimation.DecideMode(DeviceString);
            if (mode == null) {
                throw new S7CommPlusException("PLC firmware version does not support legitimation");
            }
            if (username.Length != 0 && mode == Legitimation.Mode.LEGACY) {
                throw new S7CommPlusException("PLC firmware supports only the legacy legitimation, which has no user name; "
                        + "log in with the access-level password and no username");
            }
            byte[] challenge = await ReadChallengeAsync(cancellationToken).ConfigureAwait(false);
            byte[] response;
            long address;
            if (mode == Legitimation.Mode.LEGACY) {
                if (challenge.Length != 20) {
                    throw new S7CommPlusException("Unexpected legacy challenge length: " + challenge.Length);
                }
                response = Legitimation.LegacyResponse(password, challenge);
                address = Protocol.Ids.SERVER_SESSION_RESPONSE;
            } else {
                if (omsSecret == null) {
                    throw new S7CommPlusException("New legitimation requires the TLS OMS exporter secret, which could not be "
                            + "derived from this TLS session (it needs TLS 1.3).");
                }
                if (challenge.Length < 16) {
                    throw new S7CommPlusException("Unexpected new-mode challenge length: " + challenge.Length);
                }
                response = Legitimation.NewResponse(password, username, challenge, omsSecret);
                address = Protocol.Ids.LEGITIMATE;
            }
            byte[] reply = await SendLockedAsync(Protocol.Function.SET_VARIABLE,
                    Requests.SetVariablePayload(SessionId, address, Legitimation.ResponseValue(mode.Value, response)), 4,
                    cancellationToken).ConfigureAwait(false);
            if (mode == Legitimation.Mode.NEW) {
                omsSecret = Crypto.Sha256(omsSecret!);
            }
            CheckSetVariableReply(reply, true);
            ProtectionLevel = await ReadProtectionLevelAsync(cancellationToken).ConfigureAwait(false);
            if (ProtectionLevel == null) {
                throw new S7CommPlusException("Legitimation outcome is unverifiable: the PLC stopped reporting its protection level");
            }
            if (ProtectionLevel >= before) {
                throw new S7CommPlusAuthenticationException("Legitimation failed, protection level unchanged at "
                        + ProtectionLevel + ": the password was refused");
            }
            return true;
        } finally {
            gate.Release();
        }
    }

    /// <summary>Raises when a SetVariable reply reports a refused write (s7commplus <c>_check_set_variable_response</c>).</summary>
    internal void CheckSetVariableReply(byte[] reply, bool legitimation) {
        if (lastResponseFunction == Protocol.Function.ERROR) {
            throw new S7CommPlusException("SetVariable answered with the generic error function");
        }
        if (reply.Length == 0) {
            throw new S7CommPlusException("SetVariable response is empty");
        }
        long value;
        try {
            value = Vlq.DecodeUInt64(reply, 0).Value;
        } catch (DecodeException e) {
            throw new S7CommPlusException("Malformed SetVariable response", e);
        }
        if (legitimation && Legitimation.CredentialsRefused(value)) {
            throw new S7CommPlusAuthenticationException(
                    J.Format("Legitimation rejected by PLC (wrong password): return_value=0x%X", value));
        }
        if ((value & 0x8000) != 0) {
            throw new S7CommPlusReturnValueException(J.Format("SetVariable refused by PLC: return_value=0x%X", value), (ulong) value);
        }
    }

    /// <summary>
    /// Bytes a request frame adds to its payload, for sizing requests: the 4-byte frame header and
    /// trailer, the 14-byte request header, the IntegrityId at its longest (5 bytes) when the
    /// session sends one, and the HMAC (33 bytes) with a SessionKey. TLS, COTP and TPKT are not counted.
    /// </summary>
    internal int RequestFrameOverhead => 4 + 14 + (UsesIntegrityId ? 5 : 0) + (sessionKey != null ? 33 : 0) + 4;

    internal bool UsesIntegrityId => withIntegrityId && (ProtocolVersion >= Protocol.V2 || sessionKey != null);

    /// <summary>A request frame: V3 sealed with HMAC-SHA256 under the SessionKey, else the session's version.</summary>
    private byte[] RequestFrame(byte[] request) {
        if (sessionKey != null) {
            byte[] digest = Crypto.HmacSha256(J.CopyOf(sessionKey, 24), request);
            return Frame(Protocol.V3, ByteWriter.Concat(new byte[] {0x20}, digest, request));
        }
        return Frame(ProtocolVersion, request);
    }

    /// <summary>Sends a request and returns the reply payload after its 10-byte header.</summary>
    /// <param name="function">The request's function code.</param>
    /// <param name="payload">What follows the request header.</param>
    /// <param name="integrityTail">How many bytes of the payload follow the IntegrityId, in a session that sends one.</param>
    /// <param name="cancellationToken">Closes the session when canceled after the request went out.</param>
    internal async Task<byte[]> SendRequestAsync(int function, byte[] payload, int integrityTail, CancellationToken cancellationToken) {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try {
            return await SendLockedAsync(function, payload, integrityTail, cancellationToken).ConfigureAwait(false);
        } finally {
            gate.Release();
        }
    }

    /// <summary>
    /// Sends requests of one function, up to <paramref name="parallel"/> of them before the first reply, and returns the
    /// reply payloads in order. The PLC answers requests in the order it got them.
    /// </summary>
    internal async Task<List<byte[]>> SendRequestsAsync(int function, IReadOnlyList<byte[]> payloads, int integrityTail, int parallel,
            CancellationToken cancellationToken) {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try {
            CheckUsable();
            cancellationToken.ThrowIfCancellationRequested();
            TimeSpan timeout = ReplyTimeout(function);
            List<byte[]> replies = new(payloads.Count);
            Queue<int> waiting = new();
            int next = 0;
            while (replies.Count < payloads.Count) {
                replies.Add(await WithinAsync(timeout, "Request", async limit => {
                    while (next < payloads.Count && waiting.Count < parallel) {
                        waiting.Enqueue(await SendOnlyAsync(function, payloads[next++], integrityTail, limit).ConfigureAwait(false));
                    }
                    return await ReceiveReplyAsync(function, waiting.Dequeue(), limit).ConfigureAwait(false);
                }, cancellationToken).ConfigureAwait(false));
            }
            return replies;
        } catch (Exception) when (Connected) {
            CloseLink();
            throw;
        } finally {
            gate.Release();
        }
    }

    private TimeSpan ReplyTimeout(int function) {
        return function == Protocol.Function.EXPLORE ? options.BrowseTimeout : options.RequestTimeout;
    }

    /// <summary>Sends a request and returns its sequence number.</summary>
    private async Task<int> SendOnlyAsync(int function, byte[] payload, int integrityTail, CancellationToken cancellationToken) {
        int seq = NextSequence();
        int flags = sessionKey != null || Protocol.Function.UsesFlags34(function) ? 0x34 : 0x36;
        byte[] frame = RequestFrame(EncodeRequest(function, seq, flags, payload, integrityTail));
        await link!.SendAsync(frame, cancellationToken).ConfigureAwait(false);
        CountRequest(function);
        return seq;
    }

    private void CheckUsable() {
        if (renewalFailure is S7CommPlusException failure) {
            throw new S7CommPlusConnectionLostException(failure.Message, failure);
        }
        if (!Connected) {
            throw new S7CommPlusConnectionLostException("Connection lost");
        }
    }

    /// <summary>A request header and payload, with the IntegrityId where this session puts it.</summary>
    private byte[] EncodeRequest(int function, int seq, int flags, byte[] payload, int integrityTail) {
        byte[] header = RequestHeader(function, seq, SessionId, flags);
        if (!UsesIntegrityId) {
            return ByteWriter.Concat(header, payload);
        }
        byte[] id = Vlq.EncodeUInt32(Protocol.Function.IsRead(function) ? integrityIdRead : integrityIdWrite);
        int split = payload.Length >= integrityTail ? payload.Length - integrityTail : 0;
        return ByteWriter.Concat(header, J.CopyOf(payload, split), id, J.CopyOfRange(payload, split, payload.Length));
    }

    private void CountRequest(int function) {
        if (!UsesIntegrityId) {
            return;
        }
        if (Protocol.Function.IsRead(function)) {
            integrityIdRead = (integrityIdRead + 1) & 0xffffffffL;
        } else {
            integrityIdWrite = (integrityIdWrite + 1) & 0xffffffffL;
        }
    }

    /// <summary><see cref="SendRequestAsync"/> for a caller that holds the gate, or that no one else can call yet.</summary>
    private async Task<byte[]> SendLockedAsync(int function, byte[] payload, int integrityTail, CancellationToken cancellationToken) {
        CheckUsable();
        cancellationToken.ThrowIfCancellationRequested();
        try {
            return await WithinAsync(ReplyTimeout(function), "Request", async limit => {
                int seq = await SendOnlyAsync(function, payload, integrityTail, limit).ConfigureAwait(false);
                return await ReceiveReplyAsync(function, seq, limit).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
        } catch (Exception) {
            CloseLink();
            throw;
        }
    }

    /// <summary>What a message that arrives while the client waits for a reply is.</summary>
    internal enum Incoming {
        /// <summary>The reply, or a message too short for a response header, which its check refuses.</summary>
        REPLY,
        /// <summary>A reply to one of the 32767 requests before the awaited one, to skip.</summary>
        STALE,
        /// <summary>A subscription or alarm notification, to queue.</summary>
        NOTIFICATION
    }

    /// <summary>
    /// Sorts a message that arrives while the client waits for the reply with sequence number
    /// <c>seq</c> (s7commplus <c>_sort_incoming</c>, s7commplus-lean <c>sortIncoming</c>).
    /// </summary>
    internal static Incoming SortIncoming(byte[] data, int seq) {
        if (data.Length < 10) {
            return Incoming.REPLY;
        }
        int opcode = data[0] & 0xff;
        if (opcode == Protocol.OPCODE_NOTIFICATION) {
            return Incoming.NOTIFICATION;
        }
        if (opcode != Protocol.OPCODE_RESPONSE && opcode != Protocol.OPCODE_RESPONSE2) {
            throw new S7CommPlusException(J.Format("Unexpected S7CommPlus opcode 0x%02X while waiting for a response", opcode));
        }
        int replySequence = ((data[7] & 0xff) << 8) | (data[8] & 0xff);
        int distance = (seq - replySequence) & 0xffff;
        return distance > 0 && distance < 0x8000 ? Incoming.STALE : Incoming.REPLY;
    }

    /// <summary>Receives the reply with this function and sequence number, queueing notifications on the way.</summary>
    private async Task<byte[]> ReceiveReplyAsync(int function, int seq, CancellationToken cancellationToken) {
        int stale = 0;
        while (true) {
            byte[] data = (await ReadMessageAsync(false, cancellationToken).ConfigureAwait(false))!;
            Incoming kind = SortIncoming(data, seq);
            if (kind == Incoming.NOTIFICATION) {
                if (notifications.Size() >= MAX_QUEUED_NOTIFICATIONS) {
                    notifications.RemoveFirst();
                }
                notifications.AddLast(data);
                queued.Set();
                continue;
            }
            if (kind == Incoming.STALE) {
                LOG.Warning("Ignoring stale S7CommPlus response sequence " + (((data[7] & 0xff) << 8) | (data[8] & 0xff))
                        + " while waiting for " + seq);
                if (++stale > MAX_STALE_RESPONSES) {
                    throw new S7CommPlusException("Too many stale S7CommPlus responses while waiting for sequence " + seq);
                }
                continue;
            }
            if (data.Length < 10) {
                throw new S7CommPlusException("Response too short");
            }
            int replyFunction = ((data[3] & 0xff) << 8) | (data[4] & 0xff);
            int replySequence = ((data[7] & 0xff) << 8) | (data[8] & 0xff);
            if (replyFunction != function && replyFunction != Protocol.Function.ERROR) {
                throw new S7CommPlusException(J.Format(
                        "Response function mismatch: expected function=0x%04X, got function=0x%04X", function, replyFunction));
            }
            if (replySequence != seq) {
                throw new S7CommPlusException("Response sequence mismatch: expected seq=" + seq + ", got seq=" + replySequence);
            }
            lastResponseFunction = replyFunction;
            return ResponsePayload(function, J.CopyOfRange(data, 10, data.Length));
        }
    }

    /// <summary>
    /// Reads the next message and returns its application data; unsolicited, null when only SystemEvents had come. In a SessionKey session every
    /// fragment must be a V3 frame whose HMAC checks out; a failure closes the session, whose stream
    /// can no longer be trusted.
    /// </summary>
    private async Task<byte[]?> ReadMessageAsync(bool unsolicited, CancellationToken cancellationToken) {
        FrameReader.FragmentCheck? check = null;
        if (sessionKey != null) {
            FragmentHmac verifier = new FragmentHmac(sessionKey, keyFamily);
            check = (version, fragment) => {
                if (version != Protocol.V3) {
                    throw new S7CommPlusIntegrityException(
                            "Authenticated response used unauthenticated frame version V" + version + "; reconnect");
                }
                try {
                    return verifier.Verify(fragment);
                } catch (FragmentHmac.IntegrityFailure e) {
                    throw new S7CommPlusIntegrityException("S7CommPlus response integrity check failed: " + e.Message);
                }
            };
        }
        FrameReader.Message? message = unsolicited
                ? await reader!.ReadUnsolicitedAsync(check, cancellationToken).ConfigureAwait(false)
                : await reader!.ReadAsync(check, cancellationToken).ConfigureAwait(false);
        return message == null ? null : check != null ? message.Data : ApplicationData(message);
    }

    /// <summary>
    /// Whether a SessionKey reply carries its IntegrityId after the body rather than before it
    /// (s7commplus <c>_integrity_id_follows_body</c>): every PLCSIM reply, GetVarSubstreamed and
    /// SetVarSubstreamed on both real families, the S7-1500's write-class replies, and an S7-1200's CreateObject,
    /// SetMultiVariables and SetVariable replies.
    /// </summary>
    internal static bool IntegrityIdFollowsBody(KeyFamily family, int function) {
        if (family == KeyFamily.PLCSIM) {
            return true;
        }
        if (function == Protocol.Function.GET_VAR_SUBSTREAMED || function == Protocol.Function.SET_VAR_SUBSTREAMED) {
            return true;
        }
        if (family == KeyFamily.S7_1500) {
            return function == Protocol.Function.SET_MULTI_VARIABLES || function == Protocol.Function.SET_VARIABLE
                    || function == Protocol.Function.CREATE_OBJECT || function == Protocol.Function.DELETE_OBJECT;
        }
        return function == Protocol.Function.CREATE_OBJECT || function == Protocol.Function.SET_MULTI_VARIABLES
                || function == Protocol.Function.SET_VARIABLE;
    }

    /// <summary>
    /// The reply payload the parsers read: in a SessionKey session without the IntegrityId that
    /// leads it, where it leads (s7commplus <c>_response_payload</c>). GetMultiVariables and
    /// EXPLORE replies keep it after the body, where the parsers ignore it.
    /// </summary>
    private byte[] ResponsePayload(int function, byte[] payload) {
        lastRawPayload = payload;
        if (sessionKey == null || IntegrityIdFollowsBody(keyFamily, function)
                || function == Protocol.Function.GET_MULTI_VARIABLES || function == Protocol.Function.EXPLORE
                || payload.Length <= 1) {
            return payload;
        }
        try {
            return J.CopyOfRange(payload, Vlq.DecodeUInt32(payload, 0).Consumed, payload.Length);
        } catch (DecodeException) {
            return payload;
        }
    }

    /// <summary>A message's application data: after the integrity envelope of a V3 frame.</summary>
    internal static byte[] ApplicationData(FrameReader.Message message) {
        byte[] data = message.Data;
        if (message.Version == Protocol.V3 && data.Length > 0) {
            int hashLength = data[0] & 0xff;
            if (data.Length <= 1 + hashLength) {
                throw new S7CommPlusException("Truncated S7CommPlus V3 integrity envelope");
            }
            return J.CopyOfRange(data, 1 + hashLength, data.Length);
        }
        return data;
    }

    /// <summary>
    /// The next notification: a queued one, else the next that arrives; null once <paramref name="changed"/> completes or
    /// <paramref name="until"/> is canceled. Requests can run, and the connection can close, during the wait, and
    /// canceling it leaves the session open.
    /// </summary>
    internal async Task<byte[]?> ReceiveNotificationAsync(Task changed, CancellationToken until, CancellationToken cancellationToken) {
        while (true) {
            Task next = queued.Next;
            Link current;
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try {
                if (await NextArrivedAsync().ConfigureAwait(false) is byte[] data) {
                    return data;
                }
                current = link!;
            } finally {
                gate.Release();
            }
            if (changed.IsCompleted || until.IsCancellationRequested) {
                return null;
            }
            // Outside the gate: a request may read the bytes, or queue a notification, meanwhile.
            using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(until, cancellationToken);
            Task readable = current.WaitReadableAsync(stop.Token);
            await Task.WhenAny(readable, next, changed).ConfigureAwait(false);
            stop.Cancel();
            await readable.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <summary>A notification that is queued or has started to arrive, or null; the caller holds the gate.</summary>
    private async Task<byte[]?> NextArrivedAsync() {
        while (true) {
            if (notifications.PollFirst() is byte[] first) {
                return first;
            }
            CheckUsable();
            byte[]? data;
            try {
                if (reader!.Drained && !link!.HasInput) {
                    return null;
                }
                // Not canceled with the wait: half a frame would end the session.
                data = await WithinAsync(options.RequestTimeout, "The rest of a notification", ReadArrivedAsync,
                        CancellationToken.None).ConfigureAwait(false);
            } catch (Exception) {
                CloseLink();
                throw;
            }
            if (data == null) {
                continue; // no whole message yet
            }
            if (data.Length > 0 && data[0] == Protocol.OPCODE_NOTIFICATION) {
                return data;
            }
            LOG.Fine("Ignoring a frame that is not a notification");
        }
    }

    private async Task<byte[]?> ReadArrivedAsync(CancellationToken cancellationToken) {
        if (reader!.Drained && !await link!.FillAsync(cancellationToken).ConfigureAwait(false)) {
            return null;
        }
        return await ReadMessageAsync(true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Replenishes a subscription's notification credits: a SetVariable of its credit limit that
    /// the PLC does not answer (s7commplus <c>send_subscription_credit</c>), with flags
    /// <c>0x74</c> and the write IntegrityId.
    /// </summary>
    internal async Task SendSubscriptionCreditAsync(long subscriptionId, int creditLimit, CancellationToken cancellationToken) {
        if (creditLimit < 1 || creditLimit > 255) {
            throw new ArgumentException("credit limit must be between 1 and 255");
        }
        byte[] payload = Requests.SetVariablePayload(subscriptionId, Protocol.Ids.SUBSCRIPTION_CREDIT_LIMIT,
                new ByteWriter().U8(0).U8(DataType.INT).U16(creditLimit).ToByteArray());
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try {
            CheckUsable();
            byte[] frame = RequestFrame(EncodeRequest(Protocol.Function.SET_VARIABLE, NextSequence(), 0x74, payload, 4));
            try {
                // Not canceled with the wait that sends it: half a frame would end the session.
                await WithinAsync(options.RequestTimeout, "Credit", async limit => {
                    await link!.SendAsync(frame, limit).ConfigureAwait(false);
                    return true;
                }, CancellationToken.None).ConfigureAwait(false);
            } catch (Exception) {
                CloseLink();
                throw;
            }
            CountRequest(Protocol.Function.SET_VARIABLE);
        } finally {
            gate.Release();
        }
    }

    /// <summary>
    /// Ends the session with a DeleteObject and closes the connection, after the request in progress. When canceled it
    /// closes the connection at once. It does not throw, and this object cannot connect again.
    /// </summary>
    internal async Task CloseAsync(CancellationToken cancellationToken) {
        closing.Cancel();
        try {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        } catch (OperationCanceledException) {
            CloseLink();
            return;
        }
        try {
            if (Connected && SessionId != 0) {
                await WithinAsync(GOODBYE_TIMEOUT, "Close", async limit => {
                    byte[] request = ByteWriter.Concat(RequestHeader(Protocol.Function.DELETE_OBJECT, NextSequence(), SessionId, 0x34),
                            new byte[4]);
                    await link!.SendAsync(Frame(ProtocolVersion, request), limit).ConfigureAwait(false);
                    await reader!.ReadAsync(null, limit).ConfigureAwait(false);
                    await link!.EndAsync(limit).ConfigureAwait(false);
                    return true;
                }, cancellationToken).ConfigureAwait(false);
            }
        } catch (Exception e) {
            LOG.Fine("The session ended without a goodbye: " + e.Message);
        } finally {
            CloseLink();
            omsSecret = null;
            gate.Release();
        }
    }

    /// <summary>Drops the transport without a DeleteObject. Safe without the gate; a request in progress then fails.</summary>
    private void CloseLink() {
        ready = false;
        link?.Dispose();
    }
}
