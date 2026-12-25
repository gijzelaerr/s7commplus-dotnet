using System.Text;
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
public sealed class Connection : IDisposable {
    private static readonly Logger LOG = Logger.GetLogger(typeof(Connection));
    internal const int MAX_STALE_RESPONSES = 16;
    internal const int MAX_QUEUED_NOTIFICATIONS = 1024;
    /// <summary>How long one wait for a notification lasts before the queue, which a request fills too, is checked again.</summary>
    private const int NOTIFICATION_POLL_MILLIS = 50;

    private readonly string host;
    private readonly int port;
    private readonly ConnectionType connectionType;
    private Link link;
    private FrameReader reader;
    private int sequence;
    private long sessionId;
    private long subscriptionContainerId;
    private int protocolVersion;
    private bool tlsActive;
    private bool ready;
    private bool withIntegrityId;
    private long integrityIdRead;
    private long integrityIdWrite;
    private byte[] serverSessionVersion;
    private CreateObjectReply createObjectReply;
    private long? protectionLevel;
    private byte[] omsSecret;
    private int requestTimeout = 5000;
    private int exploreTimeout = 30000;
    private int lastResponseFunction;
    private byte[] lastRawPayload;
    private readonly LinkedList<byte[]> notifications = new();
    private byte[] sessionKey;
    private KeyFamily keyFamily = KeyFamily.S7_1500;
    private byte[] keyPublicKey;
    private string sessionKeyFingerprint;
    private bool preLegitimized;
    private int activationKeyQualifier;
    private Timer? renewal;
    private byte[] testKey2;
    private volatile IOException renewalFailure;
    /// <summary>An S7-1500 order number in the device string (s7commplus <c>_S7_1500_ORDER_NUMBER</c>).</summary>
    private static readonly System.Text.RegularExpressions.Regex S7_1500_ORDER_NUMBER = new("(?:^|;)\\s*(?:6ES7|6AG1) 51\\d-");

    /// <summary>A connection to <c>host:port</c> that <c>Connect</c> opens; nothing is sent yet.</summary>
    public Connection(string host, int port, ConnectionType connectionType) {
        this.host = host;
        this.port = port;
        this.connectionType = connectionType;
    }

    /// <summary>Options of <c>Connect</c>.</summary>
    public sealed class Options {
        internal int timeoutMillis = 5000;
        internal int? requestTimeoutMillis;
        internal int exploreTimeoutMillis = 30000;
        internal TlsOptions tls;
        internal string password = "";
        internal string sessionKeyFingerprint;
        internal byte[] sessionKeyKey2;
        internal long? renewalIntervalMillis = 25L * 60 * 1000;

        /// <summary>Options with the defaults.</summary>
        public Options() {}

        /// <summary>The timeout of the TCP connect and the session setup, in milliseconds (default 5000).</summary>
        public Options Timeout(int millis) {
            timeoutMillis = millis;
            return this;
        }

        /// <summary>The timeout of each request after the setup, in milliseconds (default: the connect timeout).</summary>
        public Options RequestTimeout(int millis) {
            requestTimeoutMillis = millis;
            return this;
        }

        /// <summary>The timeout of EXPLORE requests, which large programs answer slowly, in milliseconds (default 30000).</summary>
        public Options ExploreTimeout(int millis) {
            exploreTimeoutMillis = millis;
            return this;
        }

        /// <summary>Runs the session over TLS (S7-1200 from FW V4.3, S7-1500 from FW V2.9).</summary>
        public Options Tls(TlsOptions options) {
            tls = options;
            return this;
        }

        /// <summary>
        /// The password a V1 SessionKey session (no TLS) legitimates with during the connect. A TLS
        /// session legitimates with <c>Connection.Authenticate</c> instead.
        /// </summary>
        public Options Password(string value) {
            password = value == null ? "" : value;
            return this;
        }

        /// <summary>
        /// The bundled public key (<c>FF:HHHHHHHHHHHHHHHH</c>) to use for the SessionKey when the PLC
        /// advertises only its key family, or none.
        /// </summary>
        public Options SessionKeyFingerprint(string fingerprint) {
            sessionKeyFingerprint = fingerprint;
            return this;
        }

        /// <summary>Milliseconds between SessionKey renewals (25 minutes); null disables them.</summary>
        public Options SessionKeyRenewal(long? millis) {
            if (millis != null && millis <= 0) {
                throw new ArgumentException("renewal interval must be positive or null");
            }
            renewalIntervalMillis = millis;
            return this;
        }

        /// <summary>A fixed key2 for the SessionKey blob, so a test emulator knows the session key. Tests only.</summary>
        public Options SessionKeyKey2ForTesting(byte[] key2) {
            sessionKeyKey2 = key2 == null ? null : key2.ToArray();
            return this;
        }
    }

    /// <summary>The PLC advertised only its key family; a bundled key of it must be tried on a fresh session.</summary>
    public sealed class FamilyOnlyFingerprintException : S7CommPlusException {
        private readonly KeyFamily family;

        internal FamilyOnlyFingerprintException(KeyFamily family) : base(J.Format("PLC advertised only its public-key family %02X", family.id)) {
            this.family = family;
        }

        /// <summary>The public-key family the PLC advertised.</summary>
        public KeyFamily Family { get {
            return family;
        } }
    }

    /// <summary>The PLC refused the session with a SessionKey candidate key.</summary>
    public sealed class CandidateRejectedException : S7CommPlusException {

        internal CandidateRejectedException(string message, Exception cause) : base(message, cause) {
        }
    }

    /// <summary>Whether the session is set up and its link is up.</summary>
    public bool Connected() {
        return ready && link != null && link.Connected();
    }

    /// <summary>The session id the PLC assigned in its CreateObject reply.</summary>
    public long SessionId() {
        return sessionId;
    }

    /// <summary>The object id under which this session creates subscriptions.</summary>
    public long SubscriptionContainerId() {
        return subscriptionContainerId;
    }

    /// <summary>The negotiated S7CommPlus protocol version: 1, 2 or 3.</summary>
    public int ProtocolVersion() {
        return protocolVersion;
    }

    /// <summary>Whether the session runs over TLS.</summary>
    public bool TlsActive() {
        return tlsActive;
    }

    /// <summary>Whether the session runs with a V1 SessionKey (V3 frames sealed with HMAC-SHA256).</summary>
    public bool SessionKeyActive() {
        return sessionKey != null;
    }

    /// <summary>The public key of the SessionKey in use (<c>FF:HHHHHHHHHHHHHHHH</c>), or null without one.</summary>
    public string SessionKeyFingerprint() {
        return sessionKey == null ? null : sessionKeyFingerprint;
    }

    /// <summary>The SessionKey's key family, or null without a SessionKey.</summary>
    public KeyFamily SessionKeyFamily() {
        return sessionKey == null ? null : keyFamily;
    }

    /// <summary>
    /// SHA-256 of the TLS certificate the PLC presented (32 bytes), or null without TLS; its hex is
    /// what <c>TlsOptions.PinnedFingerprint(string)</c> takes.
    /// </summary>
    public byte[] PeerCertificateFingerprint() {
        return link is SecureLink secure ? secure.PeerFingerprint() : null;
    }

    /// <summary>The effective protection level read after the setup, or null if the PLC reported none.</summary>
    public long? ProtectionLevel() {
        return protectionLevel;
    }

    /// <summary>The ServerSessionVersion value the PLC sent in its CreateObject reply.</summary>
    public byte[] ServerSessionVersion { get {
        return serverSessionVersion == null ? null : serverSessionVersion.ToArray();
    } }

    /// <summary>What the CreateObject reply carried.</summary>
    public CreateObjectReply CreateObjectReply() {
        return createObjectReply;
    }

    /// <summary>
    /// The ObjectQualifier layout data requests (and data and alarm subscription deletes) use: V2 on
    /// a V1 SessionKey session, else the negotiated protocol version (s7commplus
    /// <c>object_qualifier_version</c> with its default V1 SessionKey profile, and
    /// <c>write_delete_qualifier_version</c>). A CPU 1512SP F-1 PN FW V1.8.4 resets the
    /// connection on a V1-layout GetMultiVariables and accepts the V2 one.
    /// </summary>
    public int QualifierVersion() {
        return QualifierVersion(protocolVersion, sessionKey != null);
    }

    internal static int QualifierVersion(int protocolVersion, bool sessionKeyActive) {
        return sessionKeyActive && protocolVersion == Protocol.V1 ? Protocol.V2 : protocolVersion;
    }

    internal byte[] OmsSecret() {
        return omsSecret;
    }

    internal void RollOmsSecret() {
        if (omsSecret != null) {
            omsSecret = Crypto.Sha256(omsSecret);
        }
    }

    internal int LastResponseFunction() {
        return lastResponseFunction;
    }

    /// <summary>Opens the session.</summary>
    public void Connect(Options options) {
        requestTimeout = options.requestTimeoutMillis ?? options.timeoutMillis;
        exploreTimeout = options.exploreTimeoutMillis;
        try {
            IsoTcpTransport transport = new IsoTcpTransport(host, port, connectionType);
            transport.Connect(options.timeoutMillis);
            link = new PlainLink(transport);
            reader = new FrameReader(link);
            if (options.tls != null) {
                InitSsl();
                SecureLink tls = TlsLink.Start(transport, host, options.tls);
                link = tls;
                reader = new FrameReader(link);
                tlsActive = true;
                omsSecret = tls.OmsSecret();
            }
            CreateSession();
            link.SetTimeout(requestTimeout);
            string overrideValue = ResolveFingerprint(createObjectReply.PublicKeyFingerprint, options.sessionKeyFingerprint);
            if (overrideValue == null && UnadvertisedKeyFamily() != null) {
                throw new FamilyOnlyFingerprintException(UnadvertisedKeyFamily());
            }
            if (tlsActive) {
                protocolVersion = Protocol.V2;
            }
            if (serverSessionVersion == null) {
                throw new S7CommPlusException(
                        "PLC did not provide a usable ServerSessionVersion attribute; S7CommPlus session setup cannot continue");
            }
            testKey2 = options.sessionKeyKey2;
            bool accepted;
            try {
                accepted = SetupSession(overrideValue, options.sessionKeyKey2);
            } catch (IOException e) {
                if (overrideValue != null) {
                    throw new CandidateRejectedException("Session failed while trying SessionKey candidate " + overrideValue, e);
                }
                throw;
            }
            if (!accepted) {
                if (overrideValue != null) {
                    throw new CandidateRejectedException("PLC rejected SessionKey candidate " + overrideValue, null);
                }
                throw new S7CommPlusException("S7CommPlus session setup was rejected by the PLC");
            }
            ready = true;
            if (protocolVersion == Protocol.V2) {
                if (!tlsActive) {
                    throw new S7CommPlusException("PLC reports V2 protocol but TLS is not active. V2 requires TLS.");
                }
                withIntegrityId = true;
                integrityIdRead = 0;
                integrityIdWrite = 0;
            } else if (protocolVersion >= Protocol.V3 && !tlsActive) {
                LOG.Warning("PLC reports V3 protocol but TLS is not enabled. Connection may not work without TLS.");
            }
            if (sessionKey != null) {
                if (keyFamily != KeyFamily.S7_1200) {
                    ActivateSession();
                } else {
                    LOG.Fine("Skipping the address-323 session activation for an S7-1200 key");
                }
                bool legitimate = options.password.Length != 0 && !preLegitimized;
                if (options.password.Length != 0 && preLegitimized) {
                    LOG.Info("PLC reports the session as already legitimized; the password is not used");
                }
                if (legitimate) {
                    V1Legitimation(options.password);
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
            protectionLevel = ReadProtectionLevel();
            if (options.password.Length != 0 && preLegitimized && protectionLevel != null && protectionLevel > 1) {
                LOG.Warning("PLC reported the session as already legitimized, so the password was not sent, but it "
                        + "restricts access (protection level " + protectionLevel + ")");
            }
            ScheduleRenewal(options.renewalIntervalMillis);
        } catch (Exception e) when (e is IOException || e is Exception) {
            Close();
            throw;
        }
    }

    /// <summary>
    /// The key candidate to use, given what the PLC advertised: null when it advertised a whole
    /// fingerprint (that wins), the override when it advertised none, and the override when it
    /// advertised only a family the override belongs to (s7commplus <c>_resolve_session_key_fingerprint</c>).
    /// </summary>
    internal static string ResolveFingerprint(string advertised, string overrideValue) {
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
    private KeyFamily UnadvertisedKeyFamily() {
        if (tlsActive || createObjectReply.PublicKeyFingerprint != null || createObjectReply.SessionChallenge == null
                || serverSessionVersion == null) {
            return null;
        }
        string device = Legitimation.SessionVersionString(serverSessionVersion);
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

    private SessionKey.Handshake Authenticate(byte[] challenge, string fingerprint, byte[] key2) {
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

    private void InitSsl() {
        int seq = NextSequence();
        byte[] request = ByteWriter.Concat(RequestHeader(Protocol.Function.INIT_SSL, seq, 0, 0x30), new byte[4]);
        link.Send(Frame(Protocol.V1, request));
        // Real PLCs answer a session without TLS with ERROR2, the emulator with INIT_SSL: not checked.
        FrameReader.Message reply = reader.Read(null);
        if (reply.Data.Length < 10) {
            throw new S7CommPlusException("InitSSL response too short");
        }
    }

    private void CreateSession() {
        int seq = NextSequence();
        byte[] request = ByteWriter.Concat(RequestHeader(Protocol.Function.CREATE_OBJECT, seq,
                Protocol.Ids.OBJECT_NULL_SERVER_SESSION, 0x36), Requests.CreateObjectPayload());
        link.Send(Frame(Protocol.V1, request));
        FrameReader.Message reply = reader.Read(null);
        byte[] data = reply.Data;
        if (data.Length < 10) {
            throw new S7CommPlusException("CreateObject response too short");
        }
        try {
            createObjectReply = S7CommPlus.CreateObjectReply.Decode(J.CopyOfRange(data, 10, data.Length));
        } catch (DecodeException e) {
            throw new S7CommPlusException("Malformed CreateObject response: " + e.Message, e);
        }
        if (createObjectReply.ObjectIds.IsEmpty()) {
            throw new S7CommPlusException("CreateObject response carries no session id (return value "
                    + ReturnValue.Of(createObjectReply.ReturnValue) + ")");
        }
        List<long> ids = createObjectReply.ObjectIds;
        sessionId = ids.Get(0);
        subscriptionContainerId = ids.Size() > 1 ? ids.Get(1) : 0;
        protocolVersion = reply.Version;
        serverSessionVersion = createObjectReply.ServerSessionVersion;
        long createReturn = createObjectReply.ReturnValue;
        preLegitimized = createReturn != 0 && ReturnValue.Of(createReturn).Code == ReturnValue.SESSION_PRE_LEGITIMIZED;
        if (serverSessionVersion == null && ReturnValue.Of(createObjectReply.ReturnValue).Failed) {
            throw new S7CommPlusException("PLC refused the session: return value "
                    + ReturnValue.Of(createObjectReply.ReturnValue));
        }
        LOG.Fine(() => J.Format("Session created: id=0x%08X version=V%d", sessionId, protocolVersion));
    }

    /// <summary>
    /// The SessionKey handshake for this session, or null: only V1 sessions without TLS whose
    /// CreateObject reply carried a challenge, with a key to use (s7commplus <c>_try_session_key_auth</c>).
    /// </summary>
    private SessionKey.Handshake SessionKeyHandshake(string overrideValue, byte[] key2) {
        byte[] challenge = createObjectReply.SessionChallenge;
        if (tlsActive || protocolVersion != Protocol.V1 || challenge == null) {
            return null;
        }
        string fingerprint = overrideValue != null ? overrideValue : createObjectReply.PublicKeyFingerprint;
        if (fingerprint == null) {
            return null;
        }
        if (PublicKeys.Get(fingerprint) == null) {
            LOG.Info("SessionKey auth: no bundled public key for " + fingerprint);
            return null;
        }
        SessionKey.Handshake handshake = Authenticate(challenge, fingerprint, key2);
        sessionKeyFingerprint = fingerprint;
        keyPublicKey = handshake.PublicKey;
        keyFamily = handshake.Family;
        return handshake;
    }

    private static byte[] SecurityKey(SessionKey.Handshake handshake) {
        return Requests.SecurityKeyStruct(SessionKey.KeyId(handshake.PublicKey), SessionKey.PublicKeyFlags(handshake.Family),
                SessionKey.KeyId(handshake.SessionKey), SessionKey.SymmetricKeyFlags(handshake.Family), handshake.Blob);
    }

    private bool SetupSession(string overrideValue, byte[] key2) {
        SessionKey.Handshake handshake;
        try {
            handshake = SessionKeyHandshake(overrideValue, key2);
        } catch (ArgumentException e) {
            LOG.Warning("SessionKey auth failed: " + e.Message);
            handshake = null;
        }
        byte[] version = serverSessionVersion;
        if (handshake != null && handshake.Family == KeyFamily.PLCSIM) {
            version = Requests.PatchPlcsimSessionVersion(version);
        }
        // TIA Portal sends the V2 qualifier when the blob's key signs; that CPU is only tested with it.
        int qualifierVersion = handshake != null && BlobKeySigns() ? Protocol.V2 : protocolVersion;
        int seq = NextSequence();
        byte[] request = ByteWriter.Concat(RequestHeader(Protocol.Function.SET_MULTI_VARIABLES, seq, sessionId, 0x34),
                Requests.SessionSetupPayload(sessionId, version, qualifierVersion, handshake == null ? null : SecurityKey(handshake)));
        link.Send(Frame(Protocol.V2, request));
        byte[] payload = ReceiveReply(Protocol.Function.SET_MULTI_VARIABLES, seq);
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
    private void ActivateSession() {
        activationKeyQualifier = sequence;
        SendRequest(Protocol.Function.SET_VARIABLE, Requests.SessionActivatePayload(sessionId, sequence), 3);
        if (lastResponseFunction == Protocol.Function.ERROR) {
            LOG.Warning("Session activation answered with the generic error function");
            return;
        }
        if (keyFamily == KeyFamily.S7_1500) {
            // The next write-class IntegrityId follows the activation's key qualifier: TIA Portal and a
            // WinCC panel activate with 4 and write with 5.
            integrityIdWrite = (activationKeyQualifier + 1) & 0xffffffffL;
        }
    }

    /// <summary>
    /// The password legitimation of a V1 SessionKey session: read the challenge (address 303),
    /// answer it with the blob for the key family (address 1846), as HarpoS7's proof of concept does.
    /// </summary>
    private void V1Legitimation(string password) {
        bool s71200 = keyFamily == KeyFamily.S7_1200;
        byte[] reply = SendRequest(Protocol.Function.GET_VAR_SUBSTREAMED,
                Requests.V1GetVarSubstreamedPayload(s71200, sessionId, Protocol.Ids.SERVER_SESSION_REQUEST, sequence), s71200 ? 3 : 4);
        byte[] challenge;
        try {
            challenge = Legitimation.DecodeChallenge(reply);
        } catch (DecodeException e) {
            throw new S7CommPlusException("Malformed GetVarSubStreamed response: " + e.Message, e);
        }
        if (challenge.Length != 20) {
            throw new S7CommPlusException("Post-auth legitimation failed: expected a 20-byte challenge");
        }
        byte[] blob = SessionKey.LegitimationBlob(challenge, keyPublicKey, keyFamily, sessionKey, password);
        byte[] response = SendRequest(Protocol.Function.SET_VAR_SUBSTREAMED, Requests.V1LegitimationPayload(sessionId, blob), 4);
        CheckV1LegitimationReply(response, lastRawPayload);
        LOG.Info("Post-auth legitimation completed");
    }

    private static bool LegitimationRejectedCode(long code) {
        return code == ReturnValue.SERVICE_SESSION_DELEGITIMATED || code == ReturnValue.SERVICE_SESSION_DELEGITIMATED_LEGACY;
    }

    /// <summary>s7commplus <c>_check_v1_legitimation_response</c>: the reply as received and with its leading IntegrityId removed.</summary>
    internal static void CheckV1LegitimationReply(byte[] payload, byte[] rawPayload) {
        long? payloadSigned = null;
        long payloadValue = 0;
        foreach (byte[] candidate in new byte[][] {rawPayload, payload}) {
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
                throw new S7CommPlusException.AuthenticationException(
                        J.Format("Post-auth legitimation rejected by PLC (wrong password): return_value=0x%X", value));
            }
            if (value < 0) {
                if (LegitimationRejectedCode((short) value)) {
                    throw new S7CommPlusException.AuthenticationException(
                            J.Format("Post-auth legitimation rejected by PLC (wrong password): return_value=0x%X", value));
                }
                throw new S7CommPlusException(J.Format("Post-auth legitimation rejected by PLC: return_value=0x%X", value));
            }
        }
        if (payloadSigned != null && LegitimationRejectedCode(payloadSigned.Value)) {
            throw new S7CommPlusException.AuthenticationException(
                    J.Format("Post-auth legitimation rejected by PLC (wrong password): return_value=0x%X", payloadValue));
        }
    }

    private void ScheduleRenewal(long? intervalMillis) {
        if (intervalMillis == null || sessionKey == null) {
            return;
        }
        if (keyFamily != KeyFamily.S7_1200 && keyFamily != KeyFamily.S7_1500) {
            LOG.Info("Automatic SessionKey renewal is not sent for key family " + keyFamily
                    + ", which refuses it; the PLC ends the session when the key expires, so reconnect before then");
            return;
        }
        long delay = intervalMillis.Value;
        Timer? timer = null;
        timer = new Timer(_ => {
            try {
                RenewSessionKey();
                lock (this) {
                    if (renewal == timer) {
                        timer!.Change(delay, Timeout.Infinite); // a fixed delay after each renewal
                    }
                }
            } catch (Exception e) {
                renewalFailure = new S7CommPlusException("SessionKey renewal failed: " + e.Message, e);
                LOG.Warning("SessionKey renewal failed: " + e.Message);
                lock (this) {
                    CloseLink();
                    if (renewal == timer) {
                        renewal = null;
                    }
                }
                timer!.Dispose();
            }
        }, null, Timeout.Infinite, Timeout.Infinite);
        renewal = timer;
        timer.Change(delay, Timeout.Infinite);
    }

    /// <summary>
    /// Renews the SessionKey while the old one is active: read a fresh challenge, write a new
    /// SecurityKey to address 1830, switch keys once the PLC accepts it (s7commplus
    /// <c>_renew_session_key_locked</c>).
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
    public void RenewSessionKey() {
        if (sessionKey == null || keyPublicKey == null) {
            throw new S7CommPlusException("Legacy SessionKey renewal prerequisites are unavailable");
        }
        byte[] reply = SendRequest(Protocol.Function.GET_VAR_SUBSTREAMED,
                Requests.GetVarSubstreamedPayload(sessionId, Protocol.Ids.SERVER_SESSION_REQUEST), 4);
        byte[] challenge;
        try {
            challenge = Legitimation.DecodeChallenge(reply);
        } catch (DecodeException e) {
            throw new S7CommPlusException("Malformed GetVarSubStreamed response: " + e.Message, e);
        }
        if (challenge.Length != 20) {
            throw new S7CommPlusException("SessionKey renewal returned an unexpected " + challenge.Length + "-byte challenge");
        }
        SessionKey.Handshake handshake = Authenticate(challenge, sessionKeyFingerprint, testKey2);
        byte[] answer = SendRequest(Protocol.Function.SET_VARIABLE,
                Requests.SetVariablePayload(sessionId, Protocol.Ids.SESSION_SETUP_LEGITIMATION, SecurityKey(handshake)), 4);
        CheckSetVariableReply(answer, false);
        sessionKey = handshake.SessionKey;
        LOG.Info("Legacy SessionKey renewed");
    }

    private long? ReadProtectionLevel() {
        try {
            byte[] reply = SendRequest(Protocol.Function.GET_VAR_SUBSTREAMED,
                    Requests.GetVarSubstreamedPayload(sessionId, Protocol.Ids.EFFECTIVE_PROTECTION_LEVEL), 4);
            return Legitimation.DecodeProtectionLevel(reply);
        } catch (Exception e) when (e is DecodeException || e is S7CommPlusException) {
            if (link == null || !link.Connected()) {
                throw e is IOException ? (IOException) e : new S7CommPlusException(e.Message, e);
            }
            LOG.Warning("PLC did not report a protection level: " + e.Message);
            return null;
        }
    }

    /// <summary>
    /// Legitimates the session with a password (and a user name, on a controller with user
    /// management), as s7commplus <c>authenticate</c> does over TLS: the firmware picks the legacy
    /// or the new exchange, and the protection level read afterwards must have dropped.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
    public void Authenticate(string password, string username) {
        if (!ready) {
            throw new S7CommPlusException("Not connected");
        }
        if (!tlsActive) {
            throw new S7CommPlusException("Legitimation requires TLS. Connect with TLS options.");
        }
        long? before = protectionLevel;
        if (before == null) {
            throw new S7CommPlusException("PLC does not report a protection level, so legitimation cannot be verified");
        }
        if (before <= 1) {
            LOG.Info("PLC already grants full access, legitimation is not required");
            return;
        }
        if (password == null || password.IsEmpty()) {
            LOG.Warning("PLC restricts access (level " + before + ") but no password was provided");
            return;
        }
        Legitimation.Mode? mode = Legitimation.DecideMode(Legitimation.SessionVersionString(serverSessionVersion));
        if (mode == null) {
            throw new S7CommPlusException("PLC firmware version does not support legitimation");
        }
        if (username.Length != 0 && mode == Legitimation.Mode.LEGACY) {
            throw new S7CommPlusException("PLC firmware supports only the legacy legitimation, which has no user name; "
                    + "log in with the access-level password and no username");
        }
        byte[] challenge;
        try {
            challenge = Legitimation.DecodeChallenge(SendRequest(Protocol.Function.GET_VAR_SUBSTREAMED,
                    Requests.GetVarSubstreamedPayload(sessionId, Protocol.Ids.SERVER_SESSION_REQUEST), 4));
        } catch (DecodeException e) {
            throw new S7CommPlusException("Malformed GetVarSubStreamed response: " + e.Message, e);
        }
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
        byte[] reply = SendRequest(Protocol.Function.SET_VARIABLE,
                Requests.SetVariablePayload(sessionId, address, Legitimation.ResponseValue(mode.Value, response)), 4);
        if (mode == Legitimation.Mode.NEW) {
            RollOmsSecret();
        }
        CheckSetVariableReply(reply, true);
        protectionLevel = ReadProtectionLevel();
        if (protectionLevel == null) {
            throw new S7CommPlusException("Legitimation outcome is unverifiable: the PLC stopped reporting its protection level");
        }
        if (protectionLevel >= before) {
            throw new S7CommPlusException.AuthenticationException("Legitimation failed, protection level unchanged at "
                    + protectionLevel + ": the password was refused");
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
            throw new S7CommPlusException.AuthenticationException(
                    J.Format("Legitimation rejected by PLC (wrong password): return_value=0x%X", value));
        }
        if ((value & 0x8000) != 0) {
            throw new S7CommPlusException.ReturnValueException(J.Format("SetVariable refused by PLC: return_value=0x%X", value), value);
        }
    }

    /// <summary>Re-reads the effective protection level.</summary>
    public long? RefreshProtectionLevel() {
        protectionLevel = ReadProtectionLevel();
        return protectionLevel;
    }

    /// <summary>
    /// Bytes a request frame adds to its payload, for sizing requests: the 4-byte frame header and
    /// trailer, the 14-byte request header, the IntegrityId at its longest (5 bytes) when the
    /// session sends one, and the HMAC (33 bytes) with a SessionKey. TLS, COTP and TPKT are not counted.
    /// </summary>
    public int RequestFrameOverhead() {
        return 4 + 14 + (UsesIntegrityId() ? 5 : 0) + (sessionKey != null ? 33 : 0) + 4;
    }

    private bool UsesIntegrityId() {
        return withIntegrityId && (protocolVersion >= Protocol.V2 || sessionKey != null);
    }

    /// <summary>A request frame: V3 sealed with HMAC-SHA256 under the SessionKey, else the session's version.</summary>
    private byte[] RequestFrame(byte[] request) {
        if (sessionKey != null) {
            byte[] digest = Crypto.HmacSha256(J.CopyOf(sessionKey, 24), request);
            return Frame(Protocol.V3, ByteWriter.Concat(new byte[] {0x20}, digest, request));
        }
        return Frame(protocolVersion, request);
    }

    /// <summary>Sends a request and returns the reply payload after its 10-byte header.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
    public byte[] SendRequest(int function, byte[] payload, int integrityTail) {
        if (renewalFailure != null) {
            throw renewalFailure;
        }
        if (!ready || link == null) {
            throw new S7CommPlusException("Not connected");
        }
        int seq = NextSequence();
        int flags = sessionKey != null || Protocol.Function.UsesFlags34(function) ? 0x34 : 0x36;
        byte[] header = RequestHeader(function, seq, sessionId, flags);
        byte[] body = payload;
        bool? reads = null;
        if (UsesIntegrityId()) {
            reads = Protocol.Function.IsRead(function);
            byte[] id = Vlq.EncodeUInt32(reads.Value ? integrityIdRead : integrityIdWrite);
            if (payload.Length >= integrityTail) {
                body = ByteWriter.Concat(J.CopyOf(payload, payload.Length - integrityTail), id,
                        J.CopyOfRange(payload, payload.Length - integrityTail, payload.Length));
            } else {
                body = ByteWriter.Concat(id, payload);
            }
        }
        try {
            link.Send(RequestFrame(ByteWriter.Concat(header, body)));
            if (reads == true) {
                integrityIdRead = (integrityIdRead + 1) & 0xffffffffL;
            } else if (reads == false) {
                integrityIdWrite = (integrityIdWrite + 1) & 0xffffffffL;
            }
            link.SetTimeout(function == Protocol.Function.EXPLORE ? exploreTimeout : requestTimeout);
            byte[] reply = ReceiveReply(function, seq);
            link.SetTimeout(requestTimeout);
            return reply;
        } catch (Exception) {
            // Where the next reply starts in the stream, or whether one still comes, is unknown.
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
    private byte[] ReceiveReply(int function, int seq) {
        int stale = 0;
        while (true) {
            byte[] data = ReadMessage();
            Incoming kind = SortIncoming(data, seq);
            if (kind == Incoming.NOTIFICATION) {
                if (notifications.Size() >= MAX_QUEUED_NOTIFICATIONS) {
                    notifications.RemoveFirst();
                }
                notifications.AddLast(data);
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
    /// Reads the next message and returns its application data. In a SessionKey session every
    /// fragment must be a V3 frame whose HMAC checks out; a failure closes the session, whose stream
    /// can no longer be trusted.
    /// </summary>
    private byte[] ReadMessage() {
        return ReadMessage(reader.Read)!;
    }

    private byte[]? ReadMessage(Func<FrameReader.FragmentCheck?, FrameReader.Message?> read) {
        if (sessionKey == null) {
            FrameReader.Message? message = read(null);
            return message == null ? null : ApplicationData(message);
        }
        FragmentHmac verifier = new FragmentHmac(sessionKey, keyFamily);
        try {
            return read((version, fragment) => {
                if (version != Protocol.V3) {
                    throw new S7CommPlusException.IntegrityException(
                            "Authenticated response used unauthenticated frame version V" + version + "; reconnect");
                }
                try {
                    return verifier.Verify(fragment);
                } catch (FragmentHmac.IntegrityFailure e) {
                    throw new S7CommPlusException.IntegrityException("S7CommPlus response integrity check failed: " + e.Message);
                }
            })?.Data;
        } catch (S7CommPlusException.IntegrityException) {
            CloseLink();
            throw;
        }
    }

    /// <summary>
    /// Whether a SessionKey reply carries its IntegrityId after the body rather than before it
    /// (s7commplus <c>_integrity_id_follows_body</c>): every PLCSIM reply, GetVarSubstreamed on
    /// both real families, the S7-1500's write-class replies, and an S7-1200's CreateObject,
    /// SetMultiVariables and SetVariable replies.
    /// </summary>
    internal static bool IntegrityIdFollowsBody(KeyFamily family, int function) {
        if (family == KeyFamily.PLCSIM) {
            return true;
        }
        if (function == Protocol.Function.GET_VAR_SUBSTREAMED) {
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
    /// The next notification: a queued one, else the next that arrives within <c>timeoutMillis</c>
    /// (0: only one that has arrived; <c>Timeout.Infinite</c>: no limit). A
    /// <see cref="S7CommPlusException.TimeoutException"/> leaves the session open. Other threads can send
    /// requests, and close the connection, during the wait.
    /// </summary>
    public byte[] ReceiveNotification(int timeoutMillis) {
        if (timeoutMillis < Timeout.Infinite) {
            throw new ArgumentException("the timeout must be 0 or more, or Timeout.Infinite");
        }
        long deadline = J.NanoTime() + timeoutMillis * 1_000_000L;
        while (true) {
            Link current;
            lock (this) {
                byte[]? data = NextArrived();
                if (data != null) {
                    return data;
                }
                current = link;
            }
            int slice = NOTIFICATION_POLL_MILLIS;
            if (timeoutMillis != Timeout.Infinite) {
                long remaining = (deadline - J.NanoTime()) / 1_000_000L;
                if (remaining <= 0) {
                    throw new S7CommPlusException.TimeoutException("No notification within " + timeoutMillis + " ms");
                }
                slice = (int) Math.Min(slice, remaining);
            }
            // Outside the lock; a request may read the bytes, or queue a notification, meanwhile.
            current.WaitReadable(slice);
        }
    }

    /// <summary>A notification that is queued or has started to arrive, or null; the caller holds the lock.</summary>
    private byte[]? NextArrived() {
        while (true) {
            byte[]? data = notifications.PollFirst();
            if (data != null) {
                return data;
            }
            if (renewalFailure != null) {
                throw renewalFailure;
            }
            if (!ready || link == null) {
                throw new S7CommPlusException.ConnectionLostException("Not connected");
            }
            try {
                if (reader.Drained()) {
                    if (!link.WaitReadable(0)) {
                        return null;
                    }
                    link.SetTimeout(requestTimeout);
                    if (!link.Fill()) {
                        continue;
                    }
                }
                link.SetTimeout(requestTimeout);
                data = ReadMessage(reader.ReadUnsolicited);
            } catch (Exception) {
                CloseLink();
                throw;
            }
            if (data != null && data.Length > 0 && (data[0] & 0xff) == Protocol.OPCODE_NOTIFICATION) {
                return data;
            }
            LOG.Fine("Ignoring a frame that is not a notification");
        }
    }

    /// <summary>
    /// Replenishes a subscription's notification credits: a SetVariable of its credit limit that
    /// the PLC does not answer (s7commplus <c>send_subscription_credit</c>), with flags
    /// <c>0x74</c> and the write IntegrityId.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
    public void SendSubscriptionCredit(long subscriptionId, int creditLimit) {
        if (creditLimit < 1 || creditLimit > 255) {
            throw new ArgumentException("credit limit must be between 1 and 255");
        }
        if (!ready || link == null) {
            throw new S7CommPlusException("Not connected");
        }
        byte[] payload = Requests.SetVariablePayload(subscriptionId, Protocol.Ids.SUBSCRIPTION_CREDIT_LIMIT,
                new ByteWriter().U8(0).U8(DataType.INT).U16(creditLimit).ToByteArray());
        int seq = NextSequence();
        byte[] header = RequestHeader(Protocol.Function.SET_VARIABLE, seq, sessionId, 0x74);
        byte[] body = payload;
        bool integrity = UsesIntegrityId();
        if (integrity) {
            body = ByteWriter.Concat(J.CopyOf(payload, payload.Length - 4), Vlq.EncodeUInt32(integrityIdWrite),
                    J.CopyOfRange(payload, payload.Length - 4, payload.Length));
        }
        link.Send(RequestFrame(ByteWriter.Concat(header, body)));
        if (integrity) {
            integrityIdWrite = (integrityIdWrite + 1) & 0xffffffffL;
        }
    }

    /// <summary>Ends the session with a DeleteObject and closes the connection.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
    public void Close() {
        if (renewal != null) {
            renewal.Dispose();
            renewal = null;
        }
        if (link != null && ready && sessionId != 0) {
            try {
                int seq = NextSequence();
                byte[] request = ByteWriter.Concat(RequestHeader(Protocol.Function.DELETE_OBJECT, seq, sessionId, 0x34), new byte[4]);
                link.Send(Frame(protocolVersion, request));
                link.SetTimeout(1000);
                reader.Read(null);
            } catch (Exception e) when (e is IOException || e is Exception) {
                // best effort
            }
        }
        if (link != null) {
            link.Dispose();
        }
        link = null;
        reader = null;
        ready = false;
        tlsActive = false;
        sessionId = 0;
        sequence = 0;
        protocolVersion = 0;
        withIntegrityId = false;
        integrityIdRead = 0;
        integrityIdWrite = 0;
        omsSecret = null;
        notifications.Clear();
        sessionKey = null;
        keyPublicKey = null;
        keyFamily = KeyFamily.S7_1500;
        sessionKeyFingerprint = null;
        preLegitimized = false;
        activationKeyQualifier = 0;
    }

    /// <summary>Same as <see cref="Close"/>.</summary>
    public void Dispose() {
        Close();
    }

    /// <summary>Drops the transport without a DeleteObject, after an integrity failure or a failed renewal.</summary>
    private void CloseLink() {
        if (link != null) {
            link.Dispose();
        }
        ready = false;
    }
}
