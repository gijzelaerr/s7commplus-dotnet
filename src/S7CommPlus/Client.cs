using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>
/// An S7CommPlus client for S7-1200 and S7-1500 PLCs.
/// </summary>
/// <example>
/// <code>
/// using Client client = new Client();
/// client.Connect("192.168.1.10", 102);
/// byte[] data = client.DbRead(1, 0, 4);
/// client.DbWrite(1, 0, new byte[] {1, 2, 3, 4});
/// </code>
/// </example>
/// <remarks>
/// This is an unofficial implementation: test it only against an isolated, non-safety-critical
/// controller.
/// </remarks>
public class Client : IDisposable {
    /// <summary>The most items one GetMultiVariables or SetMultiVariables request carries by default (as s7commplus).</summary>
    public const int MAX_ITEMS_PER_REQUEST = 50;
    /// <summary>The largest request frame a multi-item read or write, or a subscription, sends by default (as s7commplus).</summary>
    public const int MAX_REQUEST_BYTES = 900;
    private int maxItemsPerRequest = MAX_ITEMS_PER_REQUEST;
    private int maxRequestBytes = MAX_REQUEST_BYTES;
    private static readonly Logger LOG = Logger.GetLogger(typeof(Client));

    private Connection connection;

    /// <summary>Creates a client; <c>Connect</c> opens the session.</summary>
    public Client() {
    }
    private Dictionary<string, Tag> catalog;
    // What the catalog was built from, for RefreshCachesIfProgramChanged()
    private List<string> blockSignature;
    private Dictionary<long, byte[]> typeInfoTimes = new();
    // Type-info objects whose time the PLC does not answer with a filtered EXPLORE: checked by
    // the block list only
    private readonly HashSet<long> unansweredTypeInfo = new();
    private volatile bool autoRefreshTags;
    private long lastAutoRefreshCheck;
    private bool autoRefreshChecked;
    /// <summary>Least nanoseconds between two automatic program-change checks (each costs 1 + N requests).</summary>
    private const long AUTO_REFRESH_MIN_INTERVAL_NANOS = 10_000_000_000L;
    private readonly Subscriptions.Registry subscriptions = new Subscriptions.Registry();
    private int subscriptionChangeCounter = 1;
    private long subscriptionRelationId = 0x7fffc001L;
    private readonly HashSet<long> alarmSubscriptions = new();
    private readonly HashSet<long> retiredAlarmSubscriptions = new();
    private readonly LinkedList<byte[]> alarmFrames = new();
    private const int MAX_QUEUED_ALARM_FRAMES = 100;
    private S7CommPlus.ConnectionType connectionType = S7CommPlus.ConnectionType.HMI;
    // What the last Connect() was given, for Reconnect(); null before Connect() and after Close()
    private ConnectParams parameters;
    private int generation;
    private readonly object reconnectLock = new object();
    private volatile bool autoReconnect;
    private long autoReconnectMinIntervalNanos = 1_000_000_000L;
    private long lastAutoReconnect;
    private bool autoReconnected;
    // Reads with auto-reconnect in progress on this thread, so a read called from another
    // (readTag => readTags) leaves a drop to the outermost call
    private readonly ThreadLocal<int> retryDepth = new(() => 0);

    private sealed record ConnectParams(string Host, int Port, Connection.Options Options, string Password, string Username) {}

    /// <summary>The COTP identity to present (HMI by default).</summary>
    public Client ConnectionType(S7CommPlus.ConnectionType type) {
        connectionType = type;
        return this;
    }

    /// <summary>Connects without TLS.</summary>
    public void Connect(string host, int port) {
        Connect(host, port, new Connection.Options());
    }

    /// <summary>
    /// Connects with the given options. When a V1 PLC advertises only its key family, each bundled
    /// key of that family is tried on a fresh session until the PLC accepts one.
    /// </summary>
    public void Connect(string host, int port, Connection.Options options) {
        // Options.Password is that of a V1 SessionKey session; over TLS it is not used.
        Establish(new ConnectParams(host, port, options, options.tls == null ? options.password : null, null));
    }

    private void Establish(ConnectParams p) {
        Close();
        parameters = p;
        Open(p);
    }

    /// <summary>Opens a session and legitimates it; when that fails no session stays open.</summary>
    private void Open(ConnectParams p) {
        bool withPassword = p.Password != null && p.Password.Length != 0;
        if (p.Options.tls == null) {
            string previous = p.Options.password;
            p.Options.Password(withPassword ? p.Password : "");
            try {
                OpenSession(p.Host, p.Port, p.Options);
            } finally {
                p.Options.Password(previous);
            }
            return;
        }
        OpenSession(p.Host, p.Port, p.Options);
        if (withPassword) {
            try {
                connection.Authenticate(p.Password, p.Username == null ? "" : p.Username);
            } catch (Exception) {
                DropSession();
                throw;
            }
        }
    }

    private void OpenSession(string host, int port, Connection.Options options) {
        try {
            connection = Open(host, port, options, null);
        } catch (Connection.FamilyOnlyFingerprintException e) {
            List<string> candidates = PublicKeys.FingerprintsFor(e.Family);
            foreach (string candidate in candidates) {
                try {
                    connection = Open(host, port, options, candidate);
                    return;
                } catch (Connection.CandidateRejectedException) {
                    // try the next key
                }
            }
            throw new S7CommPlusException(J.Format("PLC rejected all %d bundled SessionKey candidates for public-key family %02X",
                    candidates.Size(), e.Family.id), e);
        }
    }

    private Connection Open(string host, int port, Connection.Options options, string candidate) {
        Connection fresh = new Connection(host, port, connectionType);
        string previous = options.sessionKeyFingerprint;
        if (candidate != null) {
            options.SessionKeyFingerprint(candidate);
        }
        try {
            fresh.Connect(options);
        } finally {
            options.SessionKeyFingerprint(previous);
        }
        return fresh;
    }

    /// <summary>
    /// Connects and legitimates with <c>password</c>: a TLS session afterwards with
    /// <c>Authenticate</c>, a V1 SessionKey session during the connect.
    /// </summary>
    public void Connect(string host, int port, Connection.Options options, string password, string username) {
        bool withPassword = password != null && password.Length != 0;
        if (options.tls == null && withPassword && username != null && username.Length != 0) {
            throw new S7CommPlusException("A user name login requires TLS");
        }
        Establish(new ConnectParams(host, port, options, password, username));
    }

    /// <summary>
    /// Legitimates the TLS session with a password (and a user name for user management). Once the PLC
    /// accepts them, <c>Reconnect</c> uses them too.
    /// </summary>
    public void Authenticate(string password, string username) {
        Connection c = Require();
        long? before = c.ProtectionLevel();
        c.Authenticate(password, username);
        // The level only drops when the PLC accepted a legitimation.
        ConnectParams p = parameters;
        if (p != null && c.ProtectionLevel() < before) {
            parameters = p with { Password = password, Username = username };
        }
    }

    /// <summary>Whether a session is open and its connection is up.</summary>
    public bool Connected() {
        return connection != null && connection.Connected();
    }

    /// <summary>The underlying session, for requests this class does not wrap.</summary>
    public Connection Connection() {
        return Require();
    }

    /// <summary>Most items in one multi-item read or write request (50 by default; 0 or less: no cap).</summary>
    public Client MaxItemsPerRequest(int items) {
        maxItemsPerRequest = items;
        return this;
    }

    /// <summary>The most items one multi-item request carries.</summary>
    public int MaxItemsPerRequest() {
        return maxItemsPerRequest;
    }

    /// <summary>
    /// Largest request frame a multi-item read or write, or a subscription, sends (900 by default;
    /// 0 or less disables the check). The frame runs from the S7CommPlus frame header to its
    /// trailer (see <c>Connection.RequestFrameOverhead</c>). A larger batch is split; an item too
    /// large for one request raises <c>ArgumentException</c> before anything is sent.
    /// </summary>
    public Client MaxRequestBytes(int bytes) {
        maxRequestBytes = bytes;
        return this;
    }

    /// <summary>The largest request frame a batch is split to fit.</summary>
    public int MaxRequestBytes() {
        return maxRequestBytes;
    }

    private List<RequestPlanner.Chunk<T>> Plan<T>(Connection c, List<T> items, Func<List<T>, byte[]> build) {
        return RequestPlanner.Plan(items, maxItemsPerRequest, maxRequestBytes, c.RequestFrameOverhead(), build);
    }

    /// <summary>The ServerSession.Role bit that marks a secured session (TIA Portal captures; unverified on a live PLC).</summary>
    public const long SERVER_SESSION_ROLE_SECURED_BIT = 0x20000000L;

    /// <summary>The session id the PLC assigned, or 0 when not connected.</summary>
    public long SessionId() {
        return connection == null ? 0 : connection.SessionId();
    }

    /// <summary>The negotiated protocol version (1, 2 or 3), or 0 when not connected.</summary>
    public int ProtocolVersion() {
        return connection == null ? 0 : connection.ProtocolVersion();
    }

    /// <summary>Whether TLS is active on the connection.</summary>
    public bool TlsActive() {
        return connection != null && connection.TlsActive();
    }

    /// <summary>
    /// Whether the PLC advertised a secured session: bit 0x20000000 of the ServerSession.Role in
    /// its CreateObject reply (seen on secured PLCs in TIA Portal captures, not verified against a
    /// live PLC). False when the PLC sent no role.
    /// </summary>
    public bool SecuredSession() {
        long? role = connection == null || connection.CreateObjectReply() == null ? null
                : connection.CreateObjectReply().ServerSessionRole;
        return role != null && (role & SERVER_SESSION_ROLE_SECURED_BIT) != 0;
    }

    /// <summary>The ServerSession.Roles mask (attribute 305), not decoded, or null when the PLC sent none.</summary>
    public long? ServerSessionRoles { get {
        return connection == null || connection.CreateObjectReply() == null ? null
                : connection.CreateObjectReply().ServerSessionRoles;
    } }

    /// <summary>
    /// (SystemOMS, ProjectOMS) negotiated for the session: SystemOMS is the OMS session version
    /// (64 to 448 for V1 to V7); ProjectOMS, the second entry, is the loaded project's version, 0
    /// when no project is loaded, and missing when the PLC did not send it. Null before connect or
    /// when the ServerSessionVersion carries no SystemOMS.
    /// </summary>
    public long[] SessionOmsVersion() {
        return connection == null ? null : Legitimation.SessionOmsVersion(connection.ServerSessionVersion);
    }

    /// <summary>
    /// Order number, firmware and module name from the device string the PLC sent at connect
    /// (e.g. <c>1;6ES7 512-1SK01-0AB0;V1.8</c>), or null; no request is made.
    /// </summary>
    public DeviceInfo DeviceInfo() {
        byte[] version = connection == null ? null : connection.ServerSessionVersion;
        string device = version == null ? null : Legitimation.SessionVersionString(version);
        return device == null ? null : S7CommPlus.DeviceInfo.Parse(device);
    }

    /// <summary>
    /// SHA-256 of the PLC's TLS certificate (32 bytes), or null without TLS; its hex is what
    /// <c>TlsOptions.PinnedFingerprint(string)</c> takes.
    /// </summary>
    public byte[] PeerCertificateFingerprint() {
        return connection == null ? null : connection.PeerCertificateFingerprint();
    }

    /// <summary>The public key of the V1 SessionKey in use (<c>FF:HHHHHHHHHHHHHHHH</c>), or null on TLS or without one.</summary>
    public string SessionKeyFingerprint() {
        return connection == null ? null : connection.SessionKeyFingerprint();
    }

    /// <summary>The effective protection level: 0 none, 1 full access, 2 read, 3 HMI, 4 no access.</summary>
    public long? ProtectionLevel() {
        return Require().ProtectionLevel();
    }

    private Connection Require() {
        if (connection == null && parameters == null) {
            throw new S7CommPlusException("Not connected");
        }
        if (connection == null || !connection.Connected()) {
            // closed under us: by the peer, a reset or a timeout
            throw new S7CommPlusException.ConnectionLostException("Connection lost");
        }
        return connection;
    }

    /// <summary>
    /// Whether a read that finds the connection lost reconnects and runs once more (off by
    /// default). Writes are never retried, as a lost write may have been applied; nor is a read
    /// that timed out, but the next call finds the session closed and reconnects. While data or
    /// alarm subscriptions depend on the session, a read raises instead: call <c>Reconnect</c>
    /// and <c>Resubscribe</c>. Automatic reconnects are at least a second apart.
    /// </summary>
    public Client AutoReconnect(bool enabled) {
        autoReconnect = enabled;
        return this;
    }

    /// <summary>Whether reads reconnect once and run again when the connection was lost.</summary>
    public bool AutoReconnect() {
        return autoReconnect;
    }

    /// <summary>The least time between two automatic reconnects (1 s by default).</summary>
    public Client AutoReconnectMinInterval(TimeSpan interval) {
        autoReconnectMinIntervalNanos = interval.Ticks * 100;
        return this;
    }

    /// <summary>How many times the client rebuilt its session; a change means the session was replaced.</summary>
    public int ConnectionGeneration() {
        return generation;
    }

    /// <summary>
    /// Replaces the session with a new one, with the parameters (and password) of the last
    /// connect. Live data subscriptions are remembered for <c>Resubscribe</c>; alarm
    /// subscriptions must be created again, and notifications from the gap are lost. A failed
    /// attempt keeps the parameters, so it can be repeated once the PLC is back.
    /// </summary>
    public void Reconnect() {
        lock (reconnectLock) {
            RebuildSession();
        }
    }

    /// <summary>The caller holds the reconnect lock.</summary>
    private void RebuildSession() {
        ConnectParams p = parameters;
        if (p == null) {
            throw new S7CommPlusException("Not connected");
        }
        DropSession();
        Open(p);
        generation++;
    }

    /// <summary>Recreates the data subscriptions lost with the previous session; see <c>Subscriptions.RestoreResult</c>.</summary>
    public Subscriptions.RestoreResult Resubscribe() {
        Dictionary<long, long> restored = new();
        Dictionary<long, Exception> failed = new();
        foreach (Subscriptions.Spec spec in subscriptions.PendingRestore()) {
            long id;
            try {
                id = CreateSubscription(spec.Items, spec.CycleMs, spec.CreditLimit, spec.CreditStep, spec.QueueSize);
            } catch (Exception e) when (e is IOException || e is Exception) {
                LOG.Warning(J.Format("Could not restore subscription 0x%x: %s", spec.SubscriptionId, e.Message));
                failed.Put(spec.SubscriptionId, e);
                continue;
            }
            spec.Callbacks.ForEach(callback => subscriptions.AddCallback(id, callback));
            subscriptions.MarkRestored(spec);
            restored.Put(spec.SubscriptionId, id);
        }
        return new Subscriptions.RestoreResult(restored, failed);
    }

    /// <summary>The data subscriptions lost with the last session that <c>Resubscribe</c> would recreate.</summary>
    public List<Subscriptions.Spec> LostSubscriptions() {
        return subscriptions.PendingRestore();
    }

    /// <summary>Stops remembering the subscriptions lost with the previous session.</summary>
    public void ForgetLostSubscriptions() {
        subscriptions.ForgetPendingRestore();
    }

    private T Retrying<T>(Func<T> read) {
        if (!autoReconnect || retryDepth.Value > 0) {
            return read();
        }
        retryDepth.Value = 1;
        try {
            int started = generation;
            try {
                return read();
            } catch (S7CommPlusException.ConnectionLostException e) {
                if (!Recover(started, e)) {
                    throw;
                }
            }
            LOG.Info("Retrying the read on the new session");
            return read();
        } finally {
            retryDepth.Value = 0;
        }
    }

    /// <summary>Whether to run a read again after it found the connection lost; reconnects if needed.</summary>
    private bool Recover(int started, S7CommPlusException.ConnectionLostException lost) {
        lock (reconnectLock) {
            if (generation != started) {
                return true; // another call rebuilt the session already
            }
            if (parameters == null) {
                return false;
            }
            if (!subscriptions.IsEmpty() || subscriptions.PendingRestore().Count != 0 || alarmSubscriptions.Count != 0) {
                throw new S7CommPlusException.ConnectionLostException("Connection lost while data or alarm subscriptions "
                        + "depend on the session; auto-reconnect does not rebuild it silently. Call Reconnect(), then "
                        + "Resubscribe() (or ForgetLostSubscriptions()) and create alarm subscriptions again.", lost);
            }
            long now = J.NanoTime();
            if (autoReconnected && now - lastAutoReconnect < autoReconnectMinIntervalNanos) {
                LOG.Fine("Connection lost; the last automatic reconnect was too recent to try again");
                return false;
            }
            LOG.Info("Connection lost (" + lost.Message + "); reconnecting");
            try {
                RebuildSession();
            } finally {
                lastAutoReconnect = J.NanoTime();
                autoReconnected = true;
            }
            return true;
        }
    }

    /// <summary>One region of a data block.</summary>
    public sealed record DbRange(int Db, long Start, int Size) {}

    /// <summary>One region of a data block to write.</summary>
    public sealed record DbChunk(int Db, long Start, byte[] Data) {}

    /// <summary>Reads bytes from a data block.</summary>
    public byte[] DbRead(int db, long start, int size) {
        return Retrying(() => {
            byte[] value = DbReadMulti(J.ListOf(new DbRange(db, start, size))).Get(0);
            if (value == null) {
                throw new S7CommPlusException("Read failed: PLC returned error for item");
            }
            return value;
        });
    }

    /// <summary>Reads several data block regions in one request; a region the PLC could not read is null.</summary>
    public List<byte[]> DbReadMulti(List<DbRange> ranges) {
        return Retrying(() => {
            Connection c = Require();
            List<byte[]> results = new();
            foreach (RequestPlanner.Chunk<DbRange> chunk in Plan(c, ranges, part => {
                List<Requests.Address> addresses = new();
                foreach (DbRange range in part) {
                    addresses.Add(Requests.RangeAddress(Requests.DbArea(range.Db), Protocol.Ids.DB_VALUE_ACTUAL, range.Start,
                            range.Size));
                }
                return Requests.ReadPayload(addresses, c.QualifierVersion());
            })) {
                byte[] reply = c.SendRequest(Protocol.Function.GET_MULTI_VARIABLES, chunk.Payload, 4);
                results.AddAll(Replies.ReadValues(reply, chunk.Items.Size()));
            }
            return results;
        });
    }

    /// <summary>Writes bytes to a data block.</summary>
    public void DbWrite(int db, long start, byte[] data) {
        DbWriteMulti(J.ListOf(new DbChunk(db, start, data)));
    }

    /// <summary>
    /// Writes several data block regions, in as many requests as <c>MaxItemsPerRequest</c> and
    /// <c>MaxRequestBytes</c> need, in order (so not atomically).
    /// </summary>
    public void DbWriteMulti(List<DbChunk> writes) {
        Connection c = Require();
        List<RequestPlanner.Chunk<DbChunk>> chunks = Plan(c, writes, part => {
            List<Requests.Address> addresses = new();
            List<byte[]> values = new();
            foreach (DbChunk write in part) {
                addresses.Add(Requests.RangeAddress(Requests.DbArea(write.Db), Protocol.Ids.DB_VALUE_ACTUAL, write.Start,
                        write.Data.Length));
                values.Add(Requests.BlobValue(write.Data));
            }
            return Requests.WritePayload(addresses, values, c.QualifierVersion());
        });
        foreach (RequestPlanner.Chunk<DbChunk> chunk in chunks) {
            try {
                byte[] reply = c.SendRequest(Protocol.Function.SET_MULTI_VARIABLES, chunk.Payload, 4);
                Replies.CheckWrite(reply, chunk.Items.Size());
            } catch (S7CommPlusException.ReturnValueException) {
                throw; // the PLC answered: refused items, not an interruption
            } catch (IOException e) {
                if (chunk.Start == 0) {
                    throw;
                }
                throw new S7CommPlusException.WriteInterruptedException(new(), chunk.Start, chunk.Items.Size(),
                        writes.Size(), e);
            }
        }
    }

    /// <summary>
    /// Reads bytes from a controller area by its native RID: <c>Protocol.Ids.NATIVE_THE_M_AREA_RID</c>
    /// (82) for markers, 80 inputs, 81 outputs, 83 counters, 84 timers.
    /// </summary>
    public byte[] ReadArea(long areaRid, long start, int size) {
        return Retrying(() => {
            Connection c = Require();
            Requests.Address address = Requests.RangeAddress(areaRid, Protocol.Ids.CONTROLLER_AREA_VALUE_ACTUAL, start, size);
            byte[] reply = c.SendRequest(Protocol.Function.GET_MULTI_VARIABLES, Requests.ReadPayload(J.ListOf(address), c.QualifierVersion()), 4);
            byte[] value = Replies.ReadValues(reply, 1).Get(0);
            if (value == null) {
                throw new S7CommPlusException("Area read failed");
            }
            return value;
        });
    }

    /// <summary>Writes bytes to a controller area by its native RID.</summary>
    public void WriteArea(long areaRid, long start, byte[] data) {
        Connection c = Require();
        Requests.Address address = Requests.RangeAddress(areaRid, Protocol.Ids.CONTROLLER_AREA_VALUE_ACTUAL, start, data.Length);
        byte[] reply = c.SendRequest(Protocol.Function.SET_MULTI_VARIABLES,
                Requests.WritePayload(J.ListOf(address), J.ListOf<byte[]>(Requests.BlobValue(data)), c.QualifierVersion()), 4);
        Replies.CheckWrite(reply, 1);
    }

    /// <summary>
    /// EXPLOREs an object's children with the given attributes (all when empty) and returns the raw
    /// reply payload, return value first.
    /// </summary>
    public byte[] Explore(long exploreId, List<long> attributes) {
        Connection c = Require();
        byte[] reply = c.SendRequest(Protocol.Function.EXPLORE, Requests.ExplorePayload(exploreId, attributes), 5);
        Replies.CheckReturnValue(reply, J.Format("EXPLORE of 0x%08X", exploreId));
        return reply;
    }

    /// <summary>
    /// An object of the PLC program: its RelationId, class, name, the block number it sent (null
    /// for objects that are not blocks), and the language, know-how protection and unlinked flag
    /// when the reply carries them (<c>ProgramObjects</c> asks only for the name and number).
    /// </summary>
    public sealed record ProgramObject(long Rid, long ClassId, string Name, long? BlockNumber, long? LanguageCode, bool KnowhowProtected, bool Unlinked) {
        /// <summary>An object without language, protection or unlinked flag.</summary>
        public ProgramObject(long Rid, long ClassId, string Name, long? BlockNumber)
            : this(Rid, ClassId, Name, BlockNumber, null, false, false) {
        }

        /// <summary>The block language name, or null when the reply did not carry it.</summary>
        public string Language { get {
            return LanguageCode == null ? null : S7CommPlus.BlockProperties.LanguageName(LanguageCode.Value);
        } }

        /// <summary>
        /// A data block: class <c>Protocol.Ids.DB_CLASS_RID</c>, or <c>Protocol.Ids.TECHNOLOGY_OBJECT_CLASS_RID</c> for a
        /// technology object's DB, and a RelationId in the DB area.
        /// </summary>
        public bool IsDatablock() {
            return (ClassId == Protocol.Ids.DB_CLASS_RID || ClassId == Protocol.Ids.TECHNOLOGY_OBJECT_CLASS_RID)
                && (Rid >>> 16) == 0x8a0e;
        }

        /// <summary>The block number, or for a data block without one the low 16 bits of its RelationId.</summary>
        public long? Number { get {
            if (BlockNumber != null) {
                return BlockNumber;
            }
            return IsDatablock() ? Rid & 0xffff : null;
        } }
    }

    /// <summary>The objects of the PLC program, from an EXPLORE of thePLCProgram (name and block number).</summary>
    public List<ProgramObject> ProgramObjects() {
        byte[] reply = Explore(Protocol.Ids.NATIVE_THE_PLC_PROGRAM_RID,
                J.ListOf(Protocol.Ids.OBJECT_VARIABLE_TYPE_NAME, Protocol.Ids.BLOCK_BLOCK_NUMBER));
        return Replies.ProgramObjects(reply);
    }

    /// <summary>The data blocks of the PLC program.</summary>
    public List<ProgramObject> ListDatablocks() {
        List<ProgramObject> result = new();
        foreach (ProgramObject obj in ProgramObjects()) {
            if (obj.IsDatablock()) {
                result.Add(obj);
            }
        }
        return result;
    }

    /// <summary>
    /// EXPLOREs an object and decompresses the first zlib stream in the reply (s7commplus
    /// <c>explore_xml</c>): the XML metadata of a block or the program. Experimental.
    /// </summary>
    public string ExploreXml(long exploreId, List<long> attributes) {
        return Blobs.FindAndDecompress(Explore(exploreId, attributes));
    }

    private static readonly List<string> BLOCK_TYPES = J.ListOf("DB", "FB", "FC", "OB");

    private static void CheckBlockType(string blockType) {
        if (!BLOCK_TYPES.Contains(blockType)) {
            throw new ArgumentException("Block type " + blockType + " is not one of DB, FB, FC, OB");
        }
    }

    /// <summary><c>BlockProperties(name, blockType)</c> of a data block.</summary>
    public BlockProperties BlockProperties(string name) {
        return BlockProperties(name, "DB");
    }

    /// <summary><c>BlockProperties(number, blockType)</c> of a data block.</summary>
    public BlockProperties BlockProperties(int number) {
        return BlockProperties(number, "DB");
    }

    /// <summary>
    /// The properties TIA Portal shows for a block given by name (s7commplus
    /// <c>block_properties</c>): sizes, times, title, comment, header and, for a data block, its
    /// kind. Looks the block up with <c>.ProgramObjects()</c> first, then sends one EXPLORE of it.
    /// An OB is found only if its class is a program-cycle (2647) or cyclic-interrupt (2640) OB.
    /// Experimental; s7commplus verified it on S7-1500 only.
    /// </summary>
    public BlockProperties BlockProperties(string name, string blockType) {
        CheckBlockType(blockType);
        foreach (ProgramObject obj in ProgramObjects()) {
            bool match = blockType.Equals("DB") ? obj.IsDatablock()
                    : blockType.Equals(S7CommPlus.BlockProperties.BLOCK_TYPES.Get(obj.ClassId));
            if (match && name.Equals(obj.Name)) {
                return BlockProperties(obj.Rid);
            }
        }
        throw new S7CommPlusException("No " + (blockType.Equals("DB") ? "data block" : blockType) + " named " + name);
    }

    /// <summary>
    /// The properties of a block given by number; see <c>BlockProperties(name, blockType)</c>. A
    /// data block's RID is built from its number; an FB, FC or OB is looked up first, as FBs sit
    /// in more than one RID area.
    /// </summary>
    public BlockProperties BlockProperties(int number, string blockType) {
        CheckBlockType(blockType);
        if (number < 1 || number > 0xffff) {
            throw new ArgumentException(
                    (blockType.Equals("DB") ? "Data block" : blockType) + " number " + number + " is not 1 to 65535");
        }
        if (blockType.Equals("DB")) {
            return BlockProperties(Protocol.Ids.DB_ACCESS_AREA_BASE | number);
        }
        foreach (ProgramObject obj in ProgramObjects()) {
            if (blockType.Equals(S7CommPlus.BlockProperties.BLOCK_TYPES.Get(obj.ClassId)) && obj.BlockNumber != null
                    && obj.BlockNumber == number) {
                return BlockProperties(obj.Rid);
            }
        }
        throw new S7CommPlusException("No " + blockType + " numbered " + number);
    }


    /// <summary><c>GetComments(maxComments, maxDepth)</c> with at most 1000000 comments and 64 levels.</summary>
    public Comments GetComments() {
        return GetComments(1_000_000, 64);
    }

    /// <summary>
    /// The comments typed in TIA Portal for every data block and process area, keyed by the names
    /// <c>.Browse()</c> returns (s7commplus <c>get_comments</c>). One EXPLORE of the program
    /// fetches every block's name, interface and comments. Every member typed with a UDT or an FB
    /// gets a copy of that block's comments; the limits stop a program that expands without bound.
    /// Experimental; s7commplus verified it on S7-1200 and S7-1500 TLS sessions only.
    /// </summary>
    public Comments GetComments(int maxComments, int maxDepth) {
        Comments.Collector collector = new Comments.Collector();
        collector.Add(Explore(Protocol.Ids.NATIVE_THE_PLC_PROGRAM_RID, Comments.ATTRIBUTES));
        return collector.Resolve(maxComments, maxDepth);
    }
    private BlockProperties BlockProperties(long rid) {
        byte[] reply = Require().SendRequest(Protocol.Function.EXPLORE,
                Requests.ExplorePayload(rid, S7CommPlus.BlockProperties.ATTRIBUTES), 5);
        Replies.CheckReturnValue(reply, J.Format("Block properties of 0x%08X", rid));
        return S7CommPlus.BlockProperties.Parse(reply, rid);
    }

    /// <summary>A symbolic item to read: an access area, its LID path and a symbol CRC (0: no layout check).</summary>
    public sealed record SymbolicItem(long AccessArea, List<long> Lids, long SymbolCrc) {
    }

    /// <summary>
    /// A symbolic item to write: the value's big-endian bytes and the PValue datatype to send, as
    /// an array of that element type when <c>array</c>.
    /// </summary>
    public sealed record SymbolicWrite(long AccessArea, List<long> Lids, byte[] Data, int Datatype, bool Array, long SymbolCrc) {

        internal byte[] Value { get {
            return Array ? Requests.ArrayValue(Datatype, Data) : Requests.TypedValue(Datatype, Data);
        } }
    }

    /// <summary>
    /// Reads one variable by its LID path (symbolic access, for optimized data blocks and the
    /// native areas). Experimental, as in s7commplus.
    /// </summary>
    public byte[] ReadSymbolic(long accessArea, List<long> lids, long symbolCrc) {
        return Retrying(() => {
            byte[] value = ReadSymbolicMulti(J.ListOf(new SymbolicItem(accessArea, lids, symbolCrc))).Get(0);
            if (value == null) {
                throw new S7CommPlusException("Symbolic read failed");
            }
            return value;
        });
    }

    /// <summary>
    /// Reads several variables by their LID paths; an item the PLC could not read is null. More
    /// than fit one request (<c>MaxItemsPerRequest</c>, <c>MaxRequestBytes</c>) go out in several requests, in order.
    /// </summary>
    public List<byte[]> ReadSymbolicMulti(List<SymbolicItem> items) {
        return Retrying(() => {
            Connection c = Require();
            List<byte[]> results = new();
            foreach (RequestPlanner.Chunk<SymbolicItem> chunk in Plan(c, items, part => {
                List<Requests.Address> addresses = new();
                foreach (SymbolicItem item in part) {
                    addresses.Add(Requests.SymbolicAddress(item.AccessArea, item.Lids, item.SymbolCrc));
                }
                return Requests.ReadPayload(addresses, c.QualifierVersion());
            })) {
                byte[] reply = c.SendRequest(Protocol.Function.GET_MULTI_VARIABLES, chunk.Payload, 4);
                results.AddAll(Replies.ReadValues(reply, chunk.Items.Size()));
            }
            return results;
        });
    }

    /// <summary>Writes one variable by its LID path.</summary>
    public void WriteSymbolic(SymbolicWrite write) {
        Dictionary<long, long> errors = WriteSymbolicMulti(J.ListOf(write));
        if (errors.Count != 0) {
            throw new S7CommPlusException(J.Format("Symbolic write failed: return value 0x%016X", errors.Values.First()));
        }
    }

    /// <summary>
    /// Writes several variables by their LID paths and returns the error of each item the PLC
    /// refused, by its position (0-based). More items than fit one request go out
    /// in several requests, in order, so the batch is not atomic.
    /// </summary>
    public Dictionary<long, long> WriteSymbolicMulti(List<SymbolicWrite> writes) {
        Connection c = Require();
        List<RequestPlanner.Chunk<SymbolicWrite>> chunks = Plan(c, writes, part => {
            List<Requests.Address> addresses = new();
            List<byte[]> values = new();
            foreach (SymbolicWrite write in part) {
                addresses.Add(Requests.SymbolicAddress(write.AccessArea, write.Lids, write.SymbolCrc));
                values.Add(write.Value);
            }
            return Requests.WritePayload(addresses, values, c.QualifierVersion());
        });
        Dictionary<long, long> errors = new();
        foreach (RequestPlanner.Chunk<SymbolicWrite> chunk in chunks) {
            int start = chunk.Start;
            int count = chunk.Items.Size();
            Dictionary<long, long> itemErrors;
            try {
                byte[] reply = c.SendRequest(Protocol.Function.SET_MULTI_VARIABLES, chunk.Payload, 4);
                itemErrors = Replies.WriteErrors(reply, count);
                if (itemErrors == null) {
                    Replies.CheckWrite(reply, count); // the PLC refused the request as a whole: raises
                    throw new S7CommPlusException("Symbolic write refused");
                }
            } catch (S7CommPlusException.ReturnValueException) {
                throw;
            } catch (IOException e) {
                if (start == 0) {
                    throw;
                }
                throw new S7CommPlusException.WriteInterruptedException(errors, start, count, writes.Size(), e);
            }
            foreach (KeyValuePair<long, long> error in itemErrors.EntrySet()) {
                errors.Put(start + error.GetKey() - 1, error.GetValue());
            }
        }
        return errors;
    }

    /// <summary>
    /// Lists every tag of the data blocks and native areas (s7commplus <c>Browse()</c>): the data
    /// blocks, each one's type-info RID (a read of its LID 1), then an EXPLORE of the type-info
    /// container, combined into the symbol tree and flattened. Also refreshes the tag catalog the
    /// named reads and writes use. Experimental, as in s7commplus.
    /// </summary>
    public List<Tag> Browse() {
        return Retrying(() => {
            List<TypeInfoTree.Node> roots = new();
            List<ProgramObject> blocks = ListDatablocks();
            foreach (ProgramObject block in blocks) {
                long? number = block.Number;
                if (number == null || number == 0 || block.Rid == 0) {
                    continue;
                }
                long typeInfoRid = TypeInfoRid(block.Rid);
                if (typeInfoRid == 0) {
                    continue; // load-memory-only data block
                }
                roots.Add(TypeInfoTree.Node.Root(block.Name, block.Rid, typeInfoRid));
            }
            foreach (TypeInfoTree.ProcessArea area in TypeInfoTree.PROCESS_AREAS) {
                roots.Add(TypeInfoTree.Node.Root(area.Name, area.AccessRid, area.TypeInfoRid));
            }
            byte[] reply = Explore(Protocol.Ids.OBJECT_OMS_TYPE_INFO_CONTAINER, []);
            List<TypeInfoTree.PObject> typeObjects = TypeInfoTree.ExtractTypeInfoObjects(reply);
            TypeInfoTree.BuildTree(roots, typeObjects);
            List<Tag> tags = TypeInfoTree.Flatten(roots);
            Dictionary<string, Tag> byName = new();
            foreach (Tag tag in tags) {
                if (byName.PutIfAbsent(tag.Name, tag) != null) {
                    throw new S7CommPlusException("Duplicate symbolic tag name: " + tag.Name);
                }
            }
            catalog = byName;
            blockSignature = Signature(blocks);
            Dictionary<long, byte[]> times = new();
            HashSet<long> rootRids = new();
            roots.ForEach(root => rootRids.Add(root.relationId));
            foreach (TypeInfoTree.PObject obj in typeObjects) {
                byte[] time = obj.attributes.Get(VARIABLE_TYPE_STRUCT_MODIFICATION_TIME);
                if (rootRids.Contains(obj.relationId) && time != null && !unansweredTypeInfo.Contains(obj.relationId)) {
                    times.Put(obj.relationId, time);
                }
            }
            typeInfoTimes = times;
            return tags;
        });
    }

    /// <summary>VARIABLE_TYPE_STRUCT_MODIFICATION_TIME: when a type-info object last changed.</summary>
    private const long VARIABLE_TYPE_STRUCT_MODIFICATION_TIME = 529;

    /// <summary>The identity of a data-block list, for detecting a program change.</summary>
    private static List<string> Signature(List<ProgramObject> blocks) {
        List<string> output = new();
        foreach (ProgramObject block in blocks) {
            output.Add(block.Name + "\u0000" + (block.Number == null ? 0 : block.Number) + "\u0000" + block.Rid);
        }
        J.Sort(output);
        return output;
    }

    /// <summary>Browses the PLC and replaces the cached tag catalog.</summary>
    public List<Tag> RefreshTagCatalog() {
        return Browse();
    }

    /// <summary>
    /// Refreshes the tag catalog when the PLC program changed, and returns whether it did. Named
    /// reads and writes send symbol CRC 0, so the PLC does not check that a cached address still
    /// names the same variable. This compares the data-block list with the one the catalog was
    /// built from and, when that is unchanged, the type-info modification time of every cached
    /// data block (one small EXPLORE each); a recorded time that no longer answers counts as a
    /// change. Without a catalog it browses one. As in s7commplus, this narrows the window in
    /// which a stale address is used but does not close it (a change in a nested UDT or the PLC
    /// tag table may not show).
    /// </summary>
    public bool RefreshCachesIfProgramChanged() {
        Require();
        if (blockSignature == null || !Signature(ListDatablocks()).SequenceEqual(blockSignature)) {
            LOG.Info("The PLC data-block list changed; refreshing the tag catalog");
            RefreshTagCatalog();
            return true;
        }
        foreach (KeyValuePair<long, byte[]> entry in typeInfoTimes.ToList()) {
            long rid = entry.GetKey();
            byte[] seen = entry.GetValue();
            byte[] current = ReadTypeInfoTime(rid);
            if (!J.ArrayEquals(current, seen)) {
                LOG.Info(J.Format("Type info 0x%x changed or no longer answers; refreshing the tag catalog", rid));
                RefreshTagCatalog();
                if (current == null && J.ArrayEquals(typeInfoTimes.Get(rid), seen)) {
                    // unchanged, but the PLC does not answer the filtered EXPLORE for it: check
                    // that block by its list entry only rather than browse every time. Remembered
                    // across refreshes, which record its time again (s7commplus forgets it there,
                    // so with two such blocks it reports a change on every call).
                    unansweredTypeInfo.Add(rid);
                    typeInfoTimes.Remove(rid);
                }
                return true;
            }
        }
        return false;
    }

    /// <summary>One type-info object's modification time, or null when the PLC does not report it.</summary>
    private byte[] ReadTypeInfoTime(long rid) {
        byte[] reply = Require().SendRequest(Protocol.Function.EXPLORE,
                Requests.ExplorePayload(rid, J.ListOf(VARIABLE_TYPE_STRUCT_MODIFICATION_TIME)), 5);
        return TypeInfoTree.FindObjectAttribute(reply, rid, VARIABLE_TYPE_STRUCT_MODIFICATION_TIME);
    }

    /// <summary>
    /// Whether an unknown name, or a tag that fails to read, checks (at most every 10 s) whether
    /// the program changed and, if it did, resolves and reads again once; off by default. A write
    /// to a stale address is not detected: call <c>RefreshCachesIfProgramChanged</c> before
    /// writing after a possible download.
    /// </summary>
    public Client AutoRefreshTags(bool enabled) {
        autoRefreshTags = enabled;
        return this;
    }

    /// <summary>Whether an unknown tag name or a failed read rebrowses the tags once.</summary>
    public bool AutoRefreshTags() {
        return autoRefreshTags;
    }

    /// <summary>Runs the automatic program-change check unless one ran recently; true if it refreshed.</summary>
    private bool AutoRefreshCheck() {
        if (!autoRefreshTags) {
            return false;
        }
        long now = J.NanoTime();
        if (autoRefreshChecked && now - lastAutoRefreshCheck < AUTO_REFRESH_MIN_INTERVAL_NANOS) {
            LOG.Fine("Skipping the automatic program-change check; the last one ran recently");
            return false;
        }
        autoRefreshChecked = true;
        lastAutoRefreshCheck = now;
        return RefreshCachesIfProgramChanged();
    }

    /// <summary>A data block's type-info RID: its LID 1 (0 when it has no readable value).</summary>
    private long TypeInfoRid(long dbRid) {
        byte[] raw = ReadSymbolicMulti(J.ListOf(new SymbolicItem(dbRid, J.ListOf(1L), 0))).Get(0);
        if (raw == null || raw.Length < 4) {
            return 0;
        }
        return (raw[0] & 0xffL) << 24 | (raw[1] & 0xffL) << 16 | (raw[2] & 0xffL) << 8 | (raw[3] & 0xffL);
    }

    /// <summary>Drops the cached tag catalog, for example after a download changed the program.</summary>
    public void InvalidateTagCatalog() {
        catalog = null;
        blockSignature = null;
        typeInfoTimes = new();
        unansweredTypeInfo.Clear();
    }

    /// <summary>A tag by its browsed name, browsing first when there is no catalog yet.</summary>
    public Tag ResolveTag(string name) {
        if (catalog == null || catalog.IsEmpty()) {
            Browse();
        }
        Tag tag = catalog.Get(name);
        if (tag == null) {
            throw new S7CommPlusException.UnknownTagException("Unknown symbolic tag: " + name);
        }
        return tag;
    }

    private List<Tag> ResolveTags(IEnumerable<string> names) {
        List<Tag> tags = new();
        foreach (string name in names) {
            tags.Add(ResolveTag(name));
        }
        return tags;
    }

    /// <summary>
    /// Resolves names; with auto-refresh, an unknown name checks for a program change. The second
    /// entry is whether the caller may still run a check: not after one ran here, nor when
    /// resolving browsed the catalog, which is then current.
    /// </summary>
    private KeyValuePair<List<Tag>, bool> ResolveTagsChecking(IEnumerable<string> names) {
        bool mayCheck = catalog != null && catalog.Count != 0;
        try {
            return KeyValuePair.Create(ResolveTags(names), mayCheck);
        } catch (S7CommPlusException.UnknownTagException) {
            if (!(mayCheck && AutoRefreshCheck())) {
                throw;
            }
        }
        return KeyValuePair.Create(ResolveTags(names), false);
    }

    private List<byte[]> ReadResolved(List<Tag> tags) {
        List<SymbolicItem> items = new();
        foreach (Tag tag in tags) {
            items.Add(new SymbolicItem(tag.AccessArea, tag.Lids, 0));
        }
        return ReadSymbolicMulti(items);
    }

    /// <summary>Reads one tag by name: its raw big-endian bytes.</summary>
    public byte[] ReadTag(string name) {
        return Retrying(() => {
            byte[] value = ReadTags(J.ListOf(name)).Get(0);
            if (value == null) {
                throw new S7CommPlusException("Symbolic read failed for " + name);
            }
            return value;
        });
    }

    /// <summary>
    /// Reads tags by name; a tag the PLC could not read is null. Requests carry symbol CRC 0, as in
    /// s7commplus (real CPUs reject the browsed CRC).
    /// </summary>
    public List<byte[]> ReadTags(List<string> names) {
        return Retrying(() => {
            if (names.IsEmpty()) {
                return new List<byte[]>();
            }
            KeyValuePair<List<Tag>, bool> resolved = ResolveTagsChecking(names);
            List<byte[]> values = ReadResolved(resolved.GetKey());
            if (resolved.GetValue() && values.Contains(null) && AutoRefreshCheck()) {
                values = ReadResolved(ResolveTags(names));
            }
            return values;
        });
    }

    /// <summary>Writes one tag by name; see <c>WriteTags</c>.</summary>
    public void WriteTag(string name, byte[] data) {
        Dictionary<string, byte[]> one = new();
        one.Put(name, data);
        Dictionary<string, long> errors = WriteTags(one);
        if (errors.Count != 0) {
            throw new S7CommPlusException(J.Format("Write of %s refused: return value 0x%016X", name, errors.Get(name)));
        }
    }

    /// <summary>
    /// Writes tags by name and returns the error of each tag the PLC refused. Each value is the
    /// tag's raw big-endian bytes in the layout <c>ReadTags</c> returns: a STRING is
    /// <c>[max length, length, characters...]</c>, a WSTRING the same as big-endian UINTs, both
    /// padded to the declared length, and a DATE_AND_TIME its eight BCD bytes. A CHAR goes out as
    /// a USINT and a STRING, WSTRING or DATE_AND_TIME as an array, as s7commplus sends them.
    /// </summary>
    public Dictionary<string, long> WriteTags(Dictionary<string, byte[]> values) {
        List<string> names = new(values.KeySet());
        List<Tag> tags = ResolveTagsChecking(names).GetKey();
        List<SymbolicWrite> writes = new();
        List<string> unsupported = new();
        for (int i = 0; i < tags.Size(); i++) {
            Tag tag = tags.Get(i);
            Softdatatype.Entry entry = Softdatatype.Get(tag.Softdatatype);
            if (entry == null || entry.WriteType < 0) {
                unsupported.Add(tag.Name);
                continue;
            }
            writes.Add(new SymbolicWrite(tag.AccessArea, tag.Lids, values.Get(names.Get(i)), entry.WriteType,
                    entry.WriteArray, 0));
        }
        if (unsupported.Count != 0) {
            throw new ArgumentException("No S7CommPlus wire datatype mapping for: " + string.Join(", ", unsupported));
        }
        Dictionary<string, long> errors = new();
        foreach (KeyValuePair<long, long> error in WriteSymbolicMulti(writes).EntrySet()) {
            errors.Put(names.Get((int) error.GetKey()), error.GetValue());
        }
        return errors;
    }

    /// <summary>
    /// The leaf tags inside the struct, UDT, DTL or array <c>name</c>, in catalog order (empty
    /// when <c>name</c> is a leaf or unknown), browsing first when there is no catalog yet.
    /// </summary>
    public List<Tag> Members(string name) {
        if (catalog == null || catalog.IsEmpty()) {
            Browse();
        }
        List<Tag> members = new();
        foreach (Tag tag in catalog.Values) {
            if (Values.IsMember(name, tag.Name)) {
                members.Add(tag);
            }
        }
        return members;
    }

    /// <summary>A name's leaf tags: the tag itself, or the leaves of a struct or array.</summary>
    private sealed record ValuePlan(string Name, bool Leaf, List<Tag> Tags) {}

    private List<ValuePlan> PlanValues(IEnumerable<string> names) {
        if (catalog == null || catalog.IsEmpty()) {
            Browse();
        }
        List<ValuePlan> plans = new();
        foreach (string name in names) {
            Tag tag = catalog.Get(name);
            if (tag != null) {
                plans.Add(new ValuePlan(name, true, J.ListOf(tag)));
                continue;
            }
            List<Tag> members = Members(name);
            if (members.IsEmpty()) {
                throw new S7CommPlusException("Unknown symbolic tag: " + name);
            }
            plans.Add(new ValuePlan(name, false, members));
        }
        return plans;
    }

    /// <summary>
    /// Reads a tag, struct or array by name as a .NET value (s7commplus <c>read_value</c>). A leaf
    /// gives its decoded value (<c>Values.Decode</c>); a struct, UDT instance or array gives a
    /// <c>Dictionary&lt;string, object&gt;</c> or <c>List&lt;object&gt;</c> built from all its leaves
    /// (<c>Values.Assemble</c>), read as one batch; a DTL gives a <see cref="DateTime"/>.
    /// </summary>
    public object ReadValue(string name) {
        return Retrying(() => {
            return ReadValues(J.ListOf(name)).Get(0);
        });
    }

    /// <summary>Reads several tags, structs or arrays as one batch of leaves; see <c>ReadValue</c>.</summary>
    public List<object> ReadValues(List<string> names) {
        return Retrying(() => {
            List<ValuePlan> plans = PlanValues(names);
            List<string> leaves = new();
            foreach (ValuePlan plan in plans) {
                foreach (Tag tag in plan.Tags) {
                    leaves.Add(tag.Name);
                }
            }
            List<byte[]> raws = ReadTags(leaves);
            List<object> output = new();
            int position = 0;
            foreach (ValuePlan plan in plans) {
                List<KeyValuePair<string, object>> decoded = new();
                foreach (Tag tag in plan.Tags) {
                    byte[] raw = raws.Get(position++);
                    if (raw == null) {
                        throw new S7CommPlusException("Symbolic read failed for " + tag.Name);
                    }
                    decoded.Add(KeyValuePair.Create(tag.Name, tag.DecodeValue(raw)));
                }
                output.Add(plan.Leaf ? decoded.Get(0).GetValue() : Values.Assemble(plan.Name, decoded));
            }
            return output;
        });
    }

    /// <summary>
    /// Writes a .NET value to a tag, struct or array by name (s7commplus <c>write_value</c>).
    /// Accepts what <c>ReadValue</c> returns; a map for a struct may give only some members, a
    /// list for an array must give every element (<c>Values.Split</c>). Every leaf is encoded
    /// before anything is sent, then the leaves go out as one <c>WriteTags</c> batch, which is
    /// split over several requests when large and is then not atomic.
    /// </summary>
    public void WriteValue(string name, object value) {
        Dictionary<string, object> one = new();
        one.Put(name, value);
        WriteValues(one);
    }

    /// <summary>Writes several tags, structs or arrays as one batch of leaves; see <c>WriteValue</c>.</summary>
    public void WriteValues(Dictionary<string, object> values) {
        Dictionary<string, byte[]> encoded = new();
        foreach (ValuePlan plan in PlanValues(values.KeySet())) {
            object value = values.Get(plan.Name);
            Dictionary<string, Tag> byName = new();
            foreach (Tag tag in plan.Tags) {
                byName.Put(tag.Name, tag);
            }
            Dictionary<string, object> leafValues = new();
            if (plan.Leaf) {
                leafValues.Put(plan.Name, value);
            } else {
                leafValues = Values.Split(plan.Name, value, byName.KeySet());
            }
            if (leafValues.IsEmpty()) {
                throw new ArgumentException("Nothing to write for " + plan.Name);
            }
            foreach (KeyValuePair<string, object> leaf in leafValues.EntrySet()) {
                if (encoded.ContainsKey(leaf.GetKey())) {
                    throw new ArgumentException(leaf.GetKey() + " is written twice");
                }
                try {
                    encoded.Put(leaf.GetKey(), byName.Get(leaf.GetKey()).EncodeValue(leaf.GetValue()));
                } catch (ArgumentException e) {
                    throw new ArgumentException(leaf.GetKey() + ": " + e.Message, e);
                }
            }
        }
        Dictionary<string, long> errors = WriteTags(encoded);
        if (errors.Count != 0) {
            KeyValuePair<string, long> first = errors.EntrySet().First();
            throw new S7CommPlusException(J.Format(
                    "Write of %s refused: return value 0x%016X", first.GetKey(), first.GetValue()));
        }
    }

    /// <summary><c>CreateSubscription(items, cycleMs, creditLimit, creditStep, queueSize)</c> with a 100 ms cycle, 10 credits, step 5, queue 100.</summary>
    public long CreateSubscription(List<Subscriptions.Item> items) {
        return CreateSubscription(items, 100, 10, 5, 100);
    }

    /// <summary>
    /// Creates a data change subscription; the PLC then pushes the items' initial values and their
    /// changes. Experimental, as in s7commplus.
    /// </summary>
    public long CreateSubscription(List<Subscriptions.Item> items, long cycleMs, int creditLimit, int creditStep, int queueSize) {
        Connection c = Require();
        if (c.SubscriptionContainerId() == 0) {
            throw new S7CommPlusException("PLC did not provide a subscription container object");
        }
        if (creditStep < 0 || creditStep > 255) {
            throw new ArgumentException("credit step must be between 0 and 255");
        }
        if (queueSize <= 0) {
            throw new ArgumentException("queue size must be positive");
        }
        int changeCounter = subscriptionChangeCounter;
        Subscriptions.Request request = Subscriptions.BuildRequest(c.SubscriptionContainerId(), items, cycleMs, creditLimit,
                changeCounter, subscriptionRelationId);
        int frame = request.Payload.Length + c.RequestFrameOverhead();
        if (maxRequestBytes > 0 && frame > maxRequestBytes) {
            // a PLC answers an oversized CreateObject by dropping the connection
            throw new ArgumentException(J.Format("subscription request is %d bytes, over maxRequestBytes=%d; "
                    + "use CreateSubscriptions() to spread the items over several subscriptions", frame, maxRequestBytes));
        }
        byte[] reply = c.SendRequest(Protocol.Function.CREATE_OBJECT, request.Payload, request.IntegrityTail);
        Subscriptions.Created created = Subscriptions.ParseCreated(reply);
        if (created.ReturnValue != 0 || created.ObjectIds.IsEmpty()) {
            throw new S7CommPlusException(J.Format("Subscription creation failed: PLC returned 0x%X", created.ReturnValue));
        }
        subscriptionChangeCounter = subscriptionChangeCounter % 0xff + 1;
        subscriptionRelationId = (subscriptionRelationId + 1) & 0xffffffffL;
        long id = created.ObjectIds.Get(0);
        subscriptions.Register(id, items, cycleMs, changeCounter, creditLimit, creditStep, queueSize);
        return id;
    }

    /// <summary>
    /// Creates as many data change subscriptions as <c>items</c> needs: one request must fit
    /// <c>MaxRequestBytes</c> (about 40 items with a one-level LID path at the default), so the
    /// items are split, in order, into groups that fit, each subscribed with the same settings. An
    /// item without a reference id gets its 1-based position in <c>items</c>, so ids stay unique
    /// across the groups.
    /// </summary>
    public List<long> CreateSubscriptions(List<Subscriptions.Item> items, long cycleMs, int creditLimit, int creditStep,
            int queueSize) {
        Connection c = Require();
        List<RequestPlanner.Chunk<Subscriptions.Item>> groups = SubscriptionGroups(items, c.SubscriptionContainerId(), cycleMs,
                creditLimit, maxRequestBytes, c.RequestFrameOverhead());
        List<long> created = new();
        foreach (RequestPlanner.Chunk<Subscriptions.Item> group in groups) {
            try {
                created.Add(CreateSubscription(group.Items, cycleMs, creditLimit, creditStep, queueSize));
            } catch (Exception e) when (e is IOException || e is Exception) {
                if (created.IsEmpty()) {
                    throw;
                }
                throw new S7CommPlusException.SubscriptionsInterruptedException(created, groups.Size(), e);
            }
        }
        return created;
    }

    /// <summary>The groups createSubscriptions subscribes, in item order (s7commplus <c>_plan_subscription_groups</c>).</summary>
    internal static List<RequestPlanner.Chunk<Subscriptions.Item>> SubscriptionGroups(List<Subscriptions.Item> items, long containerId,
            long cycleMs, int creditLimit, int maxRequestBytes, int overhead) {
        if (items.IsEmpty()) {
            throw new ArgumentException("a subscription requires at least one item");
        }
        List<Subscriptions.Item> numbered = new();
        HashSet<long> used = new();
        for (int i = 0; i < items.Size(); i++) {
            Subscriptions.Item item = items.Get(i);
            Subscriptions.Item withId = item.ReferenceId != 0 ? item : item.WithReferenceId(i + 1);
            if (!used.Add(withId.ReferenceId)) {
                throw new ArgumentException("duplicate subscription reference id " + withId.ReferenceId);
            }
            numbered.Add(withId);
        }
        // the default change counter and relation id encode at least as long as the ones sent
        return RequestPlanner.Plan(numbered, 0, maxRequestBytes, overhead,
                group => Subscriptions.BuildRequest(containerId, group, cycleMs, creditLimit, 1, 0x7fffc001L).Payload);
    }

    /// <summary><c>CreateSubscriptions(items, cycleMs, creditLimit, creditStep, queueSize)</c> with a 100 ms cycle, 10 credits, step 5, queue 100.</summary>
    public List<long> CreateSubscriptions(List<Subscriptions.Item> items) {
        return CreateSubscriptions(items, 100, 10, 5, 100);
    }

    /// <summary>Subscribes to browsed tags by name, with the default settings.</summary>
    public long SubscribeTags(List<string> names) {
        List<Subscriptions.Item> items = new();
        foreach (Tag tag in ResolveTags(names)) {
            items.Add(Subscriptions.Item.Of(tag));
        }
        return CreateSubscription(items);
    }

    /// <summary>
    /// Waits up to <c>timeoutMillis</c> for a notification of <c>subscriptionId</c> (any
    /// subscription when null), replenishing credits on the way.
    /// </summary>
    public Subscriptions.Notification ReceiveSubscriptionNotification(long? subscriptionId, int timeoutMillis) {
        Connection c = Require();
        Subscriptions.Notification waiting = subscriptionId == null ? subscriptions.PopAny() : subscriptions.Pop(subscriptionId.Value);
        if (waiting != null) {
            return waiting;
        }
        long deadline = J.NanoTime() + timeoutMillis * 1_000_000L;
        while (true) {
            long remaining = (deadline - J.NanoTime()) / 1_000_000L;
            if (remaining <= 0) {
                throw new S7CommPlusException.TimeoutException("No subscription notification within " + timeoutMillis + " ms");
            }
            byte[] frame = c.ReceiveNotification((int) remaining);
            long frameSubscription = Subscriptions.SubscriptionId(frame);
            if (alarmSubscriptions.Contains(frameSubscription)) {
                QueueAlarmFrame(frame);
                continue;
            }
            if (retiredAlarmSubscriptions.Contains(frameSubscription) && !subscriptions.Contains(frameSubscription)) {
                continue; // a late frame of a deleted alarm subscription (the PLC reuses freed ids)
            }
            Subscriptions.Notification notification = Subscriptions.Parse(frame);
            int? credit = subscriptions.Route(notification);
            if (credit == null) {
                continue;
            }
            if (credit > 0) {
                c.SendSubscriptionCredit(notification.SubscriptionId, credit.Value);
            }
            long target = subscriptionId ?? notification.SubscriptionId;
            Subscriptions.Notification queued = subscriptions.Pop(target);
            if (queued != null) {
                return queued;
            }
        }
    }

    /// <summary>Calls <c>callback</c> for each notification of the subscription this client receives.</summary>
    public void AddSubscriptionCallback(long subscriptionId, Action<Subscriptions.Notification> callback) {
        subscriptions.AddCallback(subscriptionId, callback);
    }

    /// <summary>Stops calling <c>callback</c> for the notifications of a subscription.</summary>
    public void RemoveSubscriptionCallback(long subscriptionId, Action<Subscriptions.Notification> callback) {
        subscriptions.RemoveCallback(subscriptionId, callback);
    }

    /// <summary>Queue overflow and sequence-gap counters of a subscription.</summary>
    public Subscriptions.Diagnostics SubscriptionDiagnostics(long subscriptionId) {
        return subscriptions.Diagnostics(subscriptionId);
    }

    /// <summary>
    /// Deletes one data subscription (the subscription object, not the session's container, so new
    /// ones can still be created).
    /// </summary>
    public void DeleteSubscription(long subscriptionId) {
        Connection c = Require();
        if (!subscriptions.Contains(subscriptionId)) {
            throw new ArgumentException(J.Format("Unknown subscription 0x%x", subscriptionId));
        }
        c.SendRequest(Protocol.Function.DELETE_OBJECT, Subscriptions.DeleteRequest(subscriptionId, c.QualifierVersion()), 4);
        subscriptions.Unregister(subscriptionId);
    }

    private void QueueAlarmFrame(byte[] frame) {
        if (alarmFrames.Size() >= MAX_QUEUED_ALARM_FRAMES) {
            alarmFrames.RemoveFirst();
        }
        alarmFrames.AddLast(frame);
    }

    /// <summary><c>CreateAlarmSubscription(languageIds, domains, creditLimit)</c> for every language and domain, 10 credits.</summary>
    public long CreateAlarmSubscription() {
        return CreateAlarmSubscription(null, null, 10);
    }

    /// <summary>
    /// Subscribes to the PLC's alarm events. On an S7-1200 the request leaves out the domain filter
    /// and the text attributes, which it refuses, so <c>languageIds</c> and <c>domains</c> must be
    /// null there.
    /// </summary>
    public long CreateAlarmSubscription(IEnumerable<long> languageIds, IEnumerable<int> domains, int creditLimit) {
        Connection c = Require();
        if (c.SubscriptionContainerId() == 0) {
            throw new S7CommPlusException("PLC did not provide a subscription container object");
        }
        bool s71200Key = c.SessionKeyActive() && c.SessionKeyFamily() == V1SessionKey.KeyFamily.S7_1200;
        byte[] version = c.ServerSessionVersion;
        string device = version == null ? null : Legitimation.SessionVersionString(version);
        byte[] payload = Alarms.SubscriptionRequest(c.SubscriptionContainerId(), languageIds, domains, creditLimit,
                Alarms.TextsAndDomainFilter(s71200Key, device));
        byte[] reply = c.SendRequest(Protocol.Function.CREATE_OBJECT, payload, payload.Length - 11);
        Subscriptions.Created created = Subscriptions.ParseCreated(reply);
        if (created.ReturnValue != 0 || created.ObjectIds.IsEmpty()) {
            throw new S7CommPlusException(J.Format("Alarm subscription failed: PLC returned 0x%x", created.ReturnValue));
        }
        long id = created.ObjectIds.Get(0);
        alarmSubscriptions.Add(id);
        retiredAlarmSubscriptions.Remove(id);
        return id;
    }

    /// <summary>Deletes one alarm subscription; its queued and late notifications are dropped.</summary>
    public void DeleteAlarmSubscription(long subscriptionId) {
        Connection c = Require();
        if (!alarmSubscriptions.Contains(subscriptionId)) {
            throw new ArgumentException(J.Format("Unknown alarm subscription 0x%x", subscriptionId));
        }
        c.SendRequest(Protocol.Function.DELETE_OBJECT, Subscriptions.DeleteRequest(subscriptionId, c.QualifierVersion()), 4);
        alarmSubscriptions.Remove(subscriptionId);
        retiredAlarmSubscriptions.Add(subscriptionId);
        alarmFrames.RemoveIf(frame => {
            try {
                return Subscriptions.SubscriptionId(frame) == subscriptionId;
            } catch (S7CommPlusException) {
                return true;
            }
        });
    }

    /// <summary>
    /// Waits up to <c>timeoutMillis</c> for an alarm notification, routing data notifications that
    /// arrive first to their subscriptions.
    /// </summary>
    public Alarms.Notification ReceiveAlarmNotification(IEnumerable<long> languageIds, int timeoutMillis) {
        Connection c = Require();
        long deadline = J.NanoTime() + timeoutMillis * 1_000_000L;
        while (true) {
            byte[] frame = alarmFrames.PollFirst();
            if (frame == null) {
                long remaining = (deadline - J.NanoTime()) / 1_000_000L;
                if (remaining <= 0) {
                    throw new S7CommPlusException.TimeoutException("No alarm notification within " + timeoutMillis + " ms");
                }
                frame = c.ReceiveNotification((int) remaining);
            }
            long frameSubscription = Subscriptions.SubscriptionId(frame);
            if (subscriptions.Contains(frameSubscription)) {
                Subscriptions.Notification notification = Subscriptions.Parse(frame);
                int? credit = subscriptions.Route(notification);
                if (credit != null && credit > 0) {
                    c.SendSubscriptionCredit(frameSubscription, credit.Value);
                }
                continue;
            }
            if (retiredAlarmSubscriptions.Contains(frameSubscription)) {
                continue;
            }
            return Alarms.ParseNotification(frame, languageIds);
        }
    }

    /// <summary>
    /// The PLC's current alarms (a snapshot EXPLORE of the alarm subsystem; it does not need or
    /// consume a subscription), with texts in <c>languageIds</c> (all when null).
    /// </summary>
    public List<Alarms.Alarm> ReadAlarms(IEnumerable<long> languageIds) {
        Connection c = Require();
        byte[] reply = c.SendRequest(Protocol.Function.EXPLORE, Alarms.ExploreRequest(), 5);
        return Alarms.ParseExplore(reply, languageIds);
    }

    /// <summary>"RUN", "STOP" or "UNKNOWN", from an EXPLORE of theCPUexecUnit.</summary>
    public string GetCpuState() {
        return Retrying(() => {
            Connection c = Require();
            byte[] reply = c.SendRequest(Protocol.Function.EXPLORE,
                    Requests.ExplorePayload(Protocol.Ids.NATIVE_THE_CPU_EXEC_UNIT_RID, []), 5);
            Replies.CheckReturnValue(reply, "CPU state read");
            return PlcInfo.ParseCpuState(reply);
        });
    }

    /// <summary>An operating-state request as sent and answered, without judging the answer.</summary>
    public sealed record OperatingStateChange(int State, byte[] Request, byte[] Response, long ReturnValue) {}

    /// <summary>
    /// Sends an operating-state request (<c>PlcInfo.STOP</c>, <c>PlcInfo.RUN</c>, ...) and returns
    /// the raw exchange; it does not raise on a refusal. Only STOP and RUN are confirmed on real
    /// CPUs (s7commplus issue #8). This stops or starts the PLC program.
    /// </summary>
    public OperatingStateChange RequestOperatingState(int state) {
        Connection c = Require();
        byte[] payload = PlcInfo.OperatingStatePayload(state);
        byte[] reply = c.SendRequest(Protocol.Function.SET_VARIABLE, payload, 4);
        long returnValue;
        try {
            returnValue = Vlq.DecodeUInt64(reply, 0).Value;
        } catch (DecodeException e) {
            throw new S7CommPlusException("Malformed operating-state reply", e);
        }
        return new OperatingStateChange(state, payload, reply, returnValue);
    }

    /// <summary>
    /// Changes the operating state to <c>PlcInfo.STOP</c> or <c>PlcInfo.RUN</c> and waits up to
    /// <c>timeoutMillis</c> (none when negative) until the CPU reports it. A PLC that reports
    /// "UNKNOWN" before the request is not waited for. This stops or starts the PLC program: use
    /// it only where that is safe.
    /// </summary>
    public void SetPlcOperatingState(int state, long timeoutMillis) {
        string target;
        if (state == PlcInfo.STOP) {
            target = "STOP";
        } else if (state == PlcInfo.RUN) {
            target = "RUN";
        } else if (state == PlcInfo.RESET_RETENTIVE || state == PlcInfo.RUN_REDUNDANT) {
            throw new NotSupportedException("Operating state " + state + " has not been validated on a PLC; only STOP and RUN are");
        } else {
            throw new ArgumentException("Not an operating-state request: " + state);
        }
        bool wait = timeoutMillis >= 0;
        bool reportsState = wait && !GetCpuState().Equals("UNKNOWN");
        OperatingStateChange change = RequestOperatingState(state);
        Replies.CheckReturnValue(change.Response, "operating-state request " + target);
        if (!wait) {
            return;
        }
        long deadline = J.NanoTime() + timeoutMillis * 1_000_000L;
        while (true) {
            string reached = GetCpuState();
            if (reached.Equals(target) || (reached.Equals("UNKNOWN") && !reportsState)) {
                return;
            }
            if (J.NanoTime() >= deadline) {
                throw new S7CommPlusException.TimeoutException("The CPU reports " + reached + ", not " + target + ", " + timeoutMillis
                        + " ms after the request was accepted");
            }
            try {
                Thread.Sleep(200);
            } catch (ThreadInterruptedException e) {
                throw new S7CommPlusException("Interrupted while waiting for the operating state", e);
            }
        }
    }

    /// <summary>
    /// What the CPU reports about itself: its four PROFINET I&amp;amp;M records and module name, one read
    /// each, as TIA Portal's "Online &amp;amp; diagnostics" does. A refused read leaves its fields null.
    /// </summary>
    public PlcInfo.Identification ReadIdentification() {
        return Retrying(() => {
            Connection c = Require();
            Dictionary<long, byte[]> replies = new();
            foreach (KeyValuePair<long, byte[]> read in PlcInfo.IdentificationReads().EntrySet()) {
                replies.Put(read.GetKey(), c.SendRequest(Protocol.Function.GET_VAR_SUBSTREAMED, read.GetValue(), 4));
            }
            return PlcInfo.DecodeIdentification(replies);
        });
    }

    /// <summary>The PLC clock (UTC).</summary>
    public DateTimeOffset GetPlcTime() {
        return Retrying(() => {
            Connection c = Require();
            return PlcInfo.ClockFromReply(c.SendRequest(Protocol.Function.GET_VAR_SUBSTREAMED, PlcInfo.ClockReadPayload(), 4));
        });
    }

    /// <summary>Sets the PLC clock, as TIA Portal's "Set time" does.</summary>
    public void SetPlcTime(DateTimeOffset value) {
        byte[] payload = PlcInfo.ClockWritePayload(value);
        Connection c = Require();
        Replies.CheckReturnValue(c.SendRequest(Protocol.Function.SET_VARIABLE, payload, 4), "Write of the PLC time");
    }

    /// <summary>Same as <see cref="Close"/>.</summary>
    public void Dispose() {
        Close();
    }

    /// <summary>Ends the session.</summary>
    public void Close() {
        parameters = null;
        DropSession();
    }

    /// <summary>Ends the session, remembering its data subscriptions for <c>Resubscribe</c>.</summary>
    private void DropSession() {
        catalog = null;
        subscriptions.Clear();
        alarmSubscriptions.Clear();
        retiredAlarmSubscriptions.Clear();
        alarmFrames.Clear();
        if (connection != null) {
            connection.Close();
            connection = null;
        }
    }

}
