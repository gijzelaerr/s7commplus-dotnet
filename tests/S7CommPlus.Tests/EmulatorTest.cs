using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace S7CommPlus;


/// <summary>
/// The client against the Python s7commplus emulator (<c>integration/emulator.py</c>). Runs with
/// the interpreter in <c>S7COMMPLUS_PYTHON</c> (default <c>python3</c>, <c>python</c> on Windows); skipped
/// when that has no s7commplus package, unless <c>S7COMMPLUS_REQUIRE_EMULATOR</c> is set, as CI does.
/// </summary>
[Collection("emulator")]
public class EmulatorTest {
    private const string LEGACY_DEVICE = "1;6ES7 512-1DK01-0AB0 ;V2.9";
    private const string NEW_DEVICE = "1;6ES7 512-1DK01-0AB0 ;V3.1";

    /// <summary>The emulator's key2 for SessionKey sessions (integration/emulator.py).</summary>
    private static readonly byte[] KEY2 = Enumerable.Range(100, 24).Select(i => (byte) i).ToArray();

    private static string Python() =>
        Environment.GetEnvironmentVariable("S7COMMPLUS_PYTHON") ?? (OperatingSystem.IsWindows() ? "python" : "python3");

    private static string Script(string name) => Path.Combine(TestSupport.RepositoryRoot(), "integration", name);

    private static ProcessStartInfo PythonStart(string script, IEnumerable<string> arguments) {
        ProcessStartInfo start = new ProcessStartInfo(Python()) {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8,
            UseShellExecute = false,
        };
        start.Environment["PYTHONIOENCODING"] = "utf-8";
        start.Environment["PYTHONUTF8"] = "1";
        start.ArgumentList.Add(Script(script));
        foreach (string argument in arguments) {
            start.ArgumentList.Add(argument);
        }
        return start;
    }

    /// <summary>Runs an integration/*.py script and returns the lines it prints; it must exit with 0.</summary>
    private static List<string> RunPython(string script, params string[] arguments) {
        using Process process = Process.Start(PythonStart(script, arguments))!;
        process.StandardInput.Close();
        List<string> lines = new();
        for (string? line = process.StandardOutput.ReadLine(); line != null; line = process.StandardOutput.ReadLine()) {
            lines.Add(line);
        }
        Assert.True(process.WaitForExit(60_000), script + " did not finish");
        Assert.True(process.ExitCode == 0, script + " failed");
        return lines;
    }

    /// <summary>A running emulator; disposing it closes its stdin and waits for it to exit.</summary>
    internal sealed class Emulator : IDisposable {
        private readonly Process process;
        internal readonly int port;
        internal readonly string? certificate;

        internal Emulator(params string[] arguments) {
            Process? started = null;
            try {
                started = Process.Start(PythonStart("emulator.py", arguments));
            } catch (System.ComponentModel.Win32Exception e) {
                SkipOrFail("cannot run " + Python() + ": " + e.Message);
            }
            process = started!;
            string? portLine = process.StandardOutput.ReadLine();
            string? certLine = process.StandardOutput.ReadLine();
            if (portLine == null || certLine == null) {
                process.Kill();
                SkipOrFail("the emulator did not start (is s7commplus installed for " + Python() + "?)");
            }
            port = int.Parse(portLine!.Trim());
            certificate = certLine!.Trim() == "-" ? null : certLine.Trim();
        }

        private static void SkipOrFail(string reason) {
            if (Environment.GetEnvironmentVariable("S7COMMPLUS_REQUIRE_EMULATOR") != null) {
                throw new Xunit.Sdk.XunitException(reason);
            }
            Skip.If(true, reason);
        }

        internal Connection.Options Options() {
            Connection.Options options = new Connection.Options().Timeout(5000).SessionKeyKey2ForTesting(KEY2);
            if (certificate != null) {
                options.Tls(new TlsOptions().CaCertificates(certificate));
            }
            return options;
        }

        internal Client Connect(string? password = null, string username = "") {
            Client client = new Client();
            client.Connect("127.0.0.1", port, Options(), password, username);
            return client;
        }

        /// <summary>Runs one of emulator.py's stdin commands (it changes the program as a download would).</summary>
        internal void Command(string line) {
            process.StandardInput.WriteLine(line);
            process.StandardInput.Flush();
            Assert.Equal("ok", process.StandardOutput.ReadLine());
        }

        public void Dispose() {
            try {
                process.StandardInput.Close();
            } catch (IOException) {
                // already gone
            }
            if (!process.WaitForExit(10_000)) {
                process.Kill(true);
            }
            process.Dispose();
        }
    }

    private static byte[] Range(int from, int to) {
        byte[] bytes = new byte[to - from];
        for (int i = from; i < to; i++) {
            bytes[i - from] = (byte) i;
        }
        return bytes;
    }

    private static void ReadAndWrite(Client client) {
        Assert.Equal(Range(0, 16), client.DbRead(1, 0, 16));
        Assert.Equal(Range(2, 6), client.DbRead(1, 2, 4));
        client.DbWrite(7, 0, new byte[] {1, 2, 3, 4});
        Assert.Equal(new byte[] {1, 2, 3, 4}, client.DbRead(7, 0, 4));
        client.DbWrite(7, 1, new byte[] {9});
        Assert.Equal(new byte[] {1, 9, 3, 4}, client.DbRead(7, 0, 4));
        List<byte[]> values = client.DbReadMulti(new() {new Client.DbRange(1, 4, 2), new Client.DbRange(7, 0, 2)});
        Assert.Equal(2, values.Count);
        Assert.Equal(new byte[] {4, 5}, values[0]);
        Assert.Equal(new byte[] {1, 9}, values[1]);
        client.DbWriteMulti(new() {new Client.DbChunk(7, 0, new byte[] {0, 0}), new Client.DbChunk(7, 2, new byte[] {7})});
        Assert.Equal(new byte[] {0, 0, 7, 4}, client.DbRead(7, 0, 4));
    }

    [SkippableFact]
    public void PlainV1Session() {
        using Emulator emulator = new Emulator();
        using Client client = emulator.Connect();
        Assert.Equal(Protocol.V1, client.Connection().ProtocolVersion());
        Assert.False(client.Connection().TlsActive());
        Assert.NotEqual(0, client.Connection().SessionId());
        ReadAndWrite(client);
    }

    [SkippableFact]
    public void LargeReadAcrossFragments() {
        using Emulator emulator = new Emulator("--max-pdu", "64");
        using Client client = emulator.Connect();
        Assert.Equal(Range(0, 256), client.DbRead(3, 0, 256));
        ReadAndWrite(client);
    }

    [SkippableFact]
    public void ListsDatablocks() {
        using Emulator emulator = new Emulator();
        using Client client = emulator.Connect();
        List<long> numbers = new();
        foreach (Client.ProgramObject block in client.ListDatablocks()) {
            Assert.True(block.IsDatablock());
            numbers.Add(block.Number!.Value);
        }
        Assert.True(new[] {1L, 3L, 7L}.All(numbers.Contains), string.Join(",", numbers));
    }

    [SkippableFact]
    public void MissingDatablockFails() {
        using Emulator emulator = new Emulator();
        using Client client = emulator.Connect();
        Assert.ThrowsAny<S7CommPlusException>(() => client.DbRead(99, 0, 4));
        // The session survives the failed read.
        Assert.Equal(Range(0, 4), client.DbRead(1, 0, 4));
    }

    [SkippableFact]
    public void TlsV2Session() {
        using Emulator emulator = new Emulator("--version", "2", "--tls");
        using Client client = emulator.Connect();
        Assert.True(client.Connection().TlsActive());
        Assert.Equal(Protocol.V2, client.Connection().ProtocolVersion());
        ReadAndWrite(client);
    }

    [SkippableFact]
    public void TlsSessionWithFragmentedReplies() {
        using Emulator emulator = new Emulator("--version", "2", "--tls", "--max-pdu", "64");
        using Client client = emulator.Connect();
        Assert.True(client.Connection().TlsActive());
        Assert.Equal(256, client.DbRead(3, 0, 256).Length);
        ReadAndWrite(client);
    }

    [SkippableFact]
    public void LegacyLegitimation() {
        using Emulator emulator = new Emulator("--version", "2", "--tls", "--device", LEGACY_DEVICE, "--protection-level", "3",
            "--password", "secret");
        using (Client client = emulator.Connect()) {
            Assert.Equal(3L, client.ProtectionLevel());
            Assert.Throws<S7CommPlusException.AuthenticationException>(() => client.Authenticate("wrong", ""));
            Assert.Equal(3L, client.ProtectionLevel());
            client.Authenticate("secret", "");
            Assert.Equal(0L, client.ProtectionLevel());
            Assert.Equal(Range(2, 6), client.DbRead(1, 2, 4));
        }
        using (Client client = emulator.Connect("secret")) {
            Assert.Equal(0L, client.ProtectionLevel());
        }
    }

    [SkippableFact]
    public void NewLegitimation() {
        foreach (string username in new[] {"", "admin"}) {
            using Emulator emulator = new Emulator("--version", "2", "--tls", "--device", NEW_DEVICE, "--protection-level", "4",
                "--password-hex", ByteWriter.Hex(Encoding.UTF8.GetBytes("sécret")), "--username", username);
            using (Client client = emulator.Connect()) {
                Assert.Equal(4L, client.ProtectionLevel());
                client.Authenticate("sécret", username);
                Assert.Equal(0L, client.ProtectionLevel());
            }
            using (Client client = emulator.Connect()) {
                Assert.Throws<S7CommPlusException.AuthenticationException>(() => client.Authenticate("wrong", username));
                Assert.Equal(4L, client.ProtectionLevel());
            }
        }
    }

    [SkippableFact]
    public void TlsChecksThePinnedFingerprint() {
        using Emulator emulator = new Emulator("--version", "2", "--tls");
        Connection.Options options = new Connection.Options().Timeout(5000)
            .Tls(new TlsOptions().PinnedFingerprint(string.Concat(Enumerable.Repeat("00", 32))));
        using Client client = new Client();
        S7CommPlusException e = Assert.ThrowsAny<S7CommPlusException>(() => client.Connect("127.0.0.1", emulator.port, options, null, ""));
        Assert.Contains("fingerprint", e.Message);
    }

    private static string BrowseLine(Tag tag) {
        string dims = string.Join(",", tag.ArrayDimensions.Select(d => d.LowerBound + ":" + d.ElementCount));
        return string.Join("\t", tag.Name, tag.AccessSequence, tag.DataType, tag.OptAddress, tag.OptBitOffset, tag.NonoptAddress,
            tag.NonoptBitOffset, tag.SymbolCrc, tag.StringLength, dims);
    }

    /// <summary>integration/browse.py's output in a mode: --read (raw values) or --values (read_values).</summary>
    private static List<string> PythonBrowse(int port, string mode, List<string> names) {
        List<string> arguments = new() {port.ToString()};
        if (names.Count != 0) {
            arguments.Add(mode);
            arguments.AddRange(names);
        }
        return RunPython("browse.py", arguments.ToArray());
    }

    [SkippableFact]
    public void BrowseMatchesPython() {
        using Emulator emulator = new Emulator("--browse");
        using Client client = emulator.Connect();
        List<Tag> tags = client.Browse();
        List<string> names = tags.Select(tag => tag.Name).ToList();
        List<string> theirs = PythonBrowse(emulator.port, "--read", names);
        int separator = theirs.IndexOf("--");
        TestAssert.Lines(theirs.GetRange(0, separator), tags.Select(BrowseLine), "browse");
        Assert.True(tags.Count > 70, "browse listed " + tags.Count + " tags");
        Assert.True(names.Contains("DB41.aBool2d[2,4]") && names.Contains("DB6.wide"));

        List<string> ourValues = client.ReadTags(names).Select(value => value == null ? "-" : ByteWriter.Hex(value)).ToList();
        TestAssert.Lines(theirs.GetRange(separator + 1, theirs.Count - separator - 1), ourValues, "values");
    }

    /// <summary>The values Python's read_values gives for names, in value_text.py's form.</summary>
    private static List<string> PythonValues(int port, List<string> names) {
        List<string> lines = PythonBrowse(port, "--values", names);
        int separator = lines.IndexOf("--");
        return lines.GetRange(separator + 1, lines.Count - separator - 1);
    }

    private static List<string> Texts(List<object> values) => values.Select(ValueText.Text).ToList();

    [SkippableFact]
    public void TypedValuesMatchPython() {
        using Emulator emulator = new Emulator("--browse");
        using Client client = emulator.Connect();
        // The emulator serves only some of DB41's members: take the top-level names whose
        // leaves all read, and DB6 as a whole.
        List<Tag> tags = client.Browse();
        List<byte[]> raws = client.ReadTags(tags.Select(tag => tag.Name).ToList());
        List<string> order = new();
        Dictionary<string, bool> readable = new();
        for (int i = 0; i < tags.Count; i++) {
            string top = Regex.Replace(tags[i].Name, "^([^.]+\\.[^.\\[]+).*$", "$1");
            if (!readable.ContainsKey(top)) {
                order.Add(top);
                readable[top] = true;
            }
            readable[top] &= raws[i] != null;
        }
        List<string> names = new() {"DB6"};
        names.AddRange(order.Where(name => readable[name]));
        Assert.True(names.Contains("DB41.aBool2d") && names.Contains("DB6.speed"), string.Join(",", names));
        TestAssert.Lines(PythonValues(emulator.port, names), Texts(client.ReadValues(names)), "read_values");

        Dictionary<string, object> writes = new() {
            ["DB6.speed"] = -2.5,
            ["DB6.flag"] = true,
            ["DB6.name"] = "gr\u00fc\u00dfe",
            ["DB6.wide"] = "\u4e2d\u6587 text",
            ["DB6.big"] = ulong.MaxValue,
            ["DB6.count"] = -123,
            ["DB41.aBool2d"] = new List<object> {
                new List<object> {true, false, true, false, true}, new List<object> {false, false, false, false, false},
                new List<object> {true, true, true, true, true},
            },
            ["DB41.aBool"] = new Dictionary<int, bool> {[3] = true, [9] = true},
        };
        client.WriteValues(writes);
        List<string> written = writes.Keys.ToList();
        List<string> ours = Texts(client.ReadValues(written));
        TestAssert.Lines(PythonValues(emulator.port, written), ours, "written");
        Assert.Equal(new List<string> {"f:c004000000000000", "true", "\"gr\\u00fc\\u00dfe\"", "\"\\u4e2d\\u6587 text\"",
            "18446744073709551615", "-123", "[[true,false,true,false,true],[false,false,false,false,false],"
            + "[true,true,true,true,true]]"}, ours.GetRange(0, 7));
        Assert.Matches("^\\[(true|false),(true|false),(true|false),true,(true|false),(true|false),"
            + "(true|false),(true|false),(true|false),true\\]$", ours[7]);

        Assert.ThrowsAny<ArgumentException>(() => client.WriteValue("DB6.count", 40000));
        Assert.ThrowsAny<ArgumentException>(() => client.WriteValue("DB41.aBool", new List<object> {true}));
        Assert.ThrowsAny<S7CommPlusException>(() => client.ReadValue("DB6.missing"));
        Assert.Equal(-123L, client.ReadValue("DB6.count"));
    }

    [SkippableFact]
    public void CommentsMatchPython() {
        using Emulator emulator = new Emulator("--comments");
        using Client client = emulator.Connect();
        Comments comments = client.GetComments();
        List<string> ours = new() {"present\t" + string.Join(",", comments.LanguagesPresent())};
        foreach (string name in comments.Keys.OrderBy(k => k, StringComparer.Ordinal)) {
            ours.Add(name + "\t" + string.Join(",", comments.Languages(name).Keys) + "\t" + comments[name]
                + "\t" + (comments.Find(name, "de-DE") ?? "None"));
        }
        foreach (string query in new[] {"DB1.level", "DB1.limits[1]", "DB1.motor.speed", "DB3.speed", "IArea.Drive.current",
                "DB9.x", "IArea.Stop"}) {
            ours.Add("find\t" + query + "\t" + (comments.Find(query) ?? "None"));
        }
        TestAssert.Lines(RunPython("comments.py", emulator.port.ToString()), ours, "comments");
        Assert.Equal("Plant motor speed", comments["DB1.motor.speed"]);
        Assert.Equal(11, comments.Count);
    }

    [SkippableFact]
    public void BlockPropertiesMatchPython() {
        using Emulator emulator = new Emulator("--browse");
        using Client client = emulator.Connect();
        List<string> ours = new();
        foreach (int number in new[] {1, 6, 41}) {
            ours.AddRange(BlockPropertiesTest.Lines(client.BlockProperties(number)));
            ours.Add("");
        }
        TestAssert.Lines(RunPython("block_props.py", emulator.port.ToString(), "1", "6", "41"), ours, "block properties");
        Assert.Contains("number\t6", ours);

        Client.ProgramObject first = client.ListDatablocks()[0];
        Assert.Equal(client.BlockProperties(first.Name).Number, first.Number);
        Assert.ThrowsAny<S7CommPlusException>(() => client.BlockProperties("NoSuchBlock"));
        Assert.ThrowsAny<S7CommPlusException>(() => client.BlockProperties(60, "FB"));
        Assert.ThrowsAny<ArgumentException>(() => client.BlockProperties(0));
        Assert.ThrowsAny<ArgumentException>(() => client.BlockProperties(1, "UDT"));
        Assert.ThrowsAny<S7CommPlusException.ReturnValueException>(() => client.BlockProperties(999));
    }

    [SkippableFact]
    public void WriteTagsRoundTrip() {
        using Emulator emulator = new Emulator("--browse");
        using Client client = emulator.Connect();
        Tag count = client.ResolveTag("DB6.count");
        Assert.Equal("INT", count.DataType);
        Assert.Equal(0x8a0e0006L, count.AccessArea);
        byte[] text = new byte[256];
        text[0] = 254;
        text[1] = 2;
        text[2] = (byte) 'h';
        text[3] = (byte) 'i';
        Dictionary<string, byte[]> values = new() {
            ["DB6.count"] = new byte[] {0xff, 0x9c},
            ["DB6.total"] = new byte[] {0x00, 0x01, 0xe2, 0x40},
            ["DB6.ratio"] = new byte[] {0x3f, 0xc0, 0, 0},
            ["DB6.big"] = new byte[] {0x80, 0, 0, 0, 0, 0, 0, 1},
            ["DB6.name"] = text,
        };
        Assert.Empty(client.WriteTags(values));
        foreach (KeyValuePair<string, byte[]> entry in values) {
            TestAssert.Equal(entry.Value, client.ReadTag(entry.Key), entry.Key);
        }
        Assert.Equal(new byte[] {0xff, 0x9c}, client.DbRead(6, 790, 2));
        Assert.ThrowsAny<ArgumentException>(() => client.WriteTag("DB6.count", new byte[] {1}));
        Assert.ThrowsAny<S7CommPlusException>(() => client.ReadTag("DB6.missing"));
    }

    /// <summary>Subscribes to DB6.count with 3 credits (step 2), so later changes need credit frames to arrive.</summary>
    private static void SubscriptionDeliversChanges(Client client) {
        long id = client.CreateSubscription(new() {Subscriptions.Item.Of(client.ResolveTag("DB6.count"))}, 50, 3, 2, 20);
        List<long> seen = new();
        client.AddSubscriptionCallback(id, n => seen.Add(n.SequenceNumber));
        Subscriptions.Notification first = client.ReceiveSubscriptionNotification(id, 5000);
        Assert.Equal(id, first.SubscriptionId);
        Assert.Equal(new byte[] {0, 0}, first.Values[1L]);
        for (int i = 1; i <= 8; i++) {
            byte[] value = {0, (byte) i};
            client.WriteTag("DB6.count", value);
            Subscriptions.Notification n = client.ReceiveSubscriptionNotification(id, 5000);
            TestAssert.Equal(value, n.Values[1L], "change " + i);
        }
        Assert.Equal(9, seen.Count);
        Assert.Equal(0, client.SubscriptionDiagnostics(id).MissedSequenceUpdates);
        client.DeleteSubscription(id);
        Assert.ThrowsAny<ArgumentException>(() => client.DeleteSubscription(id));
        long again = client.SubscribeTags(new() {"DB6.total"});
        Assert.Equal(new byte[4], client.ReceiveSubscriptionNotification(again, 5000).Values[1L]);
    }

    [SkippableFact]
    public void Subscription() {
        using Emulator emulator = new Emulator("--browse");
        using Client client = emulator.Connect();
        SubscriptionDeliversChanges(client);
    }

    [SkippableFact]
    public void SubscriptionOnSessionKeySession() {
        using Emulator emulator = new Emulator("--sessionkey", "00:0448ACCBD5A0BFD2", "--browse");
        using Client client = emulator.Connect();
        Assert.True(client.Connection().SessionKeyActive());
        SubscriptionDeliversChanges(client);
    }

    [SkippableFact]
    public void SubscriptionOnTls() {
        using Emulator emulator = new Emulator("--version", "2", "--tls", "--browse");
        using Client client = emulator.Connect();
        SubscriptionDeliversChanges(client);
    }

    /// <summary>The lines integration/session_info.py prints for this client's session.</summary>
    private static List<string> SessionInfo(Client client) {
        long[] oms = client.SessionOmsVersion();
        DeviceInfo info = client.DeviceInfo();
        return new List<string> {
            "protocol_version\t" + client.ProtocolVersion(),
            "tls_active\t" + (client.TlsActive() ? "true" : "false"),
            "secured_session\t" + (client.SecuredSession() ? "true" : "false"),
            "server_session_roles\t" + (client.ServerSessionRoles?.ToString() ?? "-"),
            "session_oms_version\t" + (oms == null ? "-" : string.Join(",", oms)),
            "device_info\t" + (info == null ? "-" : string.Join(",", info.DeviceString, info.OrderNumber, info.Firmware,
                info.Name ?? "-", info.Family ?? "-")),
            "session_key_fingerprint\t" + (client.SessionKeyFingerprint() ?? "-"),
        };
    }

    [SkippableFact]
    public void SessionInfoMatchesPython() {
        foreach (string[] arguments in new[] {
                new string[0], new[] {"--device", "1;6ES7 512-1SK01-0AB0;V1.8"}, new[] {"--version", "2", "--tls"}}) {
            using Emulator emulator = new Emulator(arguments);
            using Client client = emulator.Connect();
            List<string> scriptArguments = new() {emulator.port.ToString()};
            if (emulator.certificate != null) {
                scriptArguments.Add(emulator.certificate);
            }
            List<string> theirs = RunPython("session_info.py", scriptArguments.ToArray());
            // the emulator sends its per-connection session number as ServerSession.Roles (305),
            // so only that both clients keep one can be compared
            List<string> ours = SessionInfo(client);
            Regex roles = new("^server_session_roles\t\\d+$");
            Assert.Equal(1, ours.RemoveAll(roles.IsMatch));
            Assert.Equal(1, theirs.RemoveAll(roles.IsMatch));
            TestAssert.Lines(theirs, ours, string.Join(" ", arguments));
        }
        using Client unconnected = new Client();
        Assert.Equal(0, unconnected.SessionId());
        Assert.Equal(0, unconnected.ProtocolVersion());
        Assert.Null(unconnected.DeviceInfo());
        Assert.Null(unconnected.SessionOmsVersion());
    }

    [SkippableFact]
    public void PeerCertificateFingerprintPinsTheCertificate() {
        using (Emulator emulator = new Emulator("--version", "2", "--tls")) {
            byte[] fingerprint;
            using (Client client = emulator.Connect()) {
                fingerprint = client.PeerCertificateFingerprint();
                Assert.Equal(32, fingerprint.Length);
                using X509Certificate2 certificate = X509Certificate2.CreateFromPem(File.ReadAllText(emulator.certificate!));
                Assert.Equal(SHA256.HashData(certificate.RawData), fingerprint);
            }
            using Client pinned = new Client();
            pinned.Connect("127.0.0.1", emulator.port, new Connection.Options().Timeout(5000)
                .Tls(new TlsOptions().PinnedFingerprint(ByteWriter.Hex(fingerprint))));
            Assert.Equal(fingerprint, pinned.PeerCertificateFingerprint());
        }
        using (Emulator emulator = new Emulator()) {
            using Client client = emulator.Connect();
            Assert.Null(client.PeerCertificateFingerprint());
        }
    }

    [SkippableFact]
    public void SessionKeySessionReportsItsFingerprint() {
        using Emulator emulator = new Emulator("--sessionkey", "00:0448ACCBD5A0BFD2");
        using Client client = emulator.Connect();
        Assert.Equal("00:0448ACCBD5A0BFD2", client.SessionKeyFingerprint());
        Assert.NotEqual(0, client.SessionId());
    }

    [SkippableFact]
    public void RefreshCachesWhenTheProgramChanges() {
        using Emulator emulator = new Emulator("--browse");
        using Client client = emulator.Connect();
        // without a catalog it browses one
        Assert.True(client.RefreshCachesIfProgramChanged());
        // the emulator does not answer the EXPLORE of a type-info object's time, which counts as
        // a change once for each of DB6 and DB41; then they are checked by the block list only
        Assert.True(client.RefreshCachesIfProgramChanged());
        Assert.True(client.RefreshCachesIfProgramChanged());
        Assert.False(client.RefreshCachesIfProgramChanged());
        Assert.False(client.RefreshCachesIfProgramChanged());
        emulator.Command("add-db 9 16"); // the data-block list changes, as after a download
        Assert.True(client.RefreshCachesIfProgramChanged());
        Assert.False(client.RefreshCachesIfProgramChanged());
        Assert.Equal(new byte[2], client.ReadTag("DB6.count"));
    }

    [SkippableFact]
    public void AutoRefreshTagsChecksOnAnUnknownName() {
        using Emulator emulator = new Emulator("--browse");
        using Client client = emulator.Connect();
        while (client.RefreshCachesIfProgramChanged()) {
            // settle the type-info objects the emulator does not answer
        }
        emulator.Command("add-db 9 16");
        // off: an unknown name raises without a check
        Assert.ThrowsAny<S7CommPlusException.UnknownTagException>(() => client.ReadTags(new() {"DB6.nope"}));
        client.AutoRefreshTags(true);
        Assert.True(client.AutoRefreshTags());
        // on: the check runs and refreshes the catalog; the name is still unknown
        Assert.ThrowsAny<S7CommPlusException.UnknownTagException>(() => client.ReadTags(new() {"DB6.nope"}));
        Assert.False(client.RefreshCachesIfProgramChanged()); // already refreshed
        Assert.Empty(client.ReadTags(new()));
        Assert.Equal(new byte[2], client.ReadTags(new() {"DB6.count"})[0]);
    }

    [SkippableFact]
    public void BatchesAreSplitByRequestSize() {
        using Emulator emulator = new Emulator("--browse");
        using Client client = emulator.Connect();
        Assert.Equal(Client.MAX_REQUEST_BYTES, client.MaxRequestBytes());
        client.MaxRequestBytes(150).MaxItemsPerRequest(0);
        List<Client.DbRange> ranges = new();
        for (int i = 0; i < 40; i++) {
            ranges.Add(new Client.DbRange(3, i * 6L, 6));
        }
        List<byte[]> values = client.DbReadMulti(ranges);
        for (int i = 0; i < 40; i++) {
            TestAssert.Equal(Range(i * 6, i * 6 + 6), values[i], "range " + i);
        }
        List<Client.DbChunk> writes = new();
        for (int i = 0; i < 20; i++) {
            writes.Add(new Client.DbChunk(3, i * 10L, new byte[] {(byte) i, (byte) (i + 1)}));
        }
        client.DbWriteMulti(writes);
        Assert.Equal(new byte[] {19, 20}, client.DbRead(3, 190, 2));
        Assert.ThrowsAny<ArgumentException>(() => client.DbWrite(3, 0, new byte[200]));

        List<Subscriptions.Item> items = new[] {"DB6.count", "DB6.total", "DB6.count", "DB6.total"}
            .Select(name => Subscriptions.Item.Of(client.ResolveTag(name))).ToList();
        client.MaxRequestBytes(200);
        Assert.ThrowsAny<ArgumentException>(() => client.CreateSubscription(items));
        List<long> ids = client.CreateSubscriptions(items);
        Assert.True(ids.Count > 1, string.Join(",", ids));
        foreach (long id in ids) {
            Assert.Equal(id, client.ReceiveSubscriptionNotification(id, 5000).SubscriptionId);
        }
    }

    [SkippableFact]
    public void AutoReconnectRunsAReadOnceMoreOnAFreshSession() {
        using Emulator emulator = new Emulator("--rst-after-read");
        using Client client = emulator.Connect();
        Assert.False(client.AutoReconnect());
        client.AutoReconnect(true).AutoReconnectMinInterval(TimeSpan.Zero);
        byte[] expected = {0, 1, 2, 3};
        // the emulator closes the connection after answering each read
        for (int i = 0; i < 3; i++) {
            Assert.Equal(expected, client.DbRead(1, 0, 4));
            Assert.Equal(i, client.ConnectionGeneration());
        }
        // a write is never replayed
        Assert.ThrowsAny<S7CommPlusException.ConnectionLostException>(() => client.DbWrite(7, 0, new byte[] {1}));
        Assert.Equal(2, client.ConnectionGeneration());
        Assert.Equal(expected, client.DbRead(1, 0, 4));
        Assert.Equal(3, client.ConnectionGeneration());
    }

    [SkippableFact]
    public void ALostConnectionIsRaisedWithoutAutoReconnect() {
        using (Emulator emulator = new Emulator("--rst-after-read")) {
            using Client client = emulator.Connect();
            Assert.Equal(new byte[] {0, 1, 2, 3}, client.DbRead(1, 0, 4));
            Assert.ThrowsAny<S7CommPlusException.ConnectionLostException>(() => client.DbRead(1, 0, 4));
            Assert.ThrowsAny<S7CommPlusException.ConnectionLostException>(() => client.DbRead(1, 0, 4));
            client.Reconnect();
            Assert.Equal(1, client.ConnectionGeneration());
            Assert.Equal(new byte[] {0, 1, 2, 3}, client.DbRead(1, 0, 4));
        }
        using Client unconnected = new Client();
        Assert.ThrowsAny<S7CommPlusException>(unconnected.Reconnect);
    }

    [SkippableFact]
    public void AutoReconnectMinIntervalHoldsBackASecondReconnect() {
        using Emulator emulator = new Emulator("--rst-after-read");
        using Client client = emulator.Connect();
        client.AutoReconnect(true).AutoReconnectMinInterval(TimeSpan.FromHours(1));
        client.DbRead(1, 0, 4);
        client.DbRead(1, 0, 4); // reconnects
        Assert.Equal(1, client.ConnectionGeneration());
        Assert.ThrowsAny<S7CommPlusException.ConnectionLostException>(() => client.DbRead(1, 0, 4));
        Assert.Equal(1, client.ConnectionGeneration());
    }

    [SkippableFact]
    public void ReconnectAndResubscribe() {
        using Emulator emulator = new Emulator("--browse");
        using Client client = emulator.Connect();
        long id = client.CreateSubscription(new() {Subscriptions.Item.Of(client.ResolveTag("DB6.count"))}, 50, 3, 2, 20);
        List<byte[]> seen = new();
        client.AddSubscriptionCallback(id, n => seen.Add(n.Values[1L]));
        client.ReceiveSubscriptionNotification(id, 5000);
        client.WriteTag("DB6.count", new byte[] {0, 5});
        client.ReceiveSubscriptionNotification(id, 5000);

        client.Reconnect();
        Assert.Equal(1, client.ConnectionGeneration());
        Assert.Equal(new[] {id}, client.LostSubscriptions().Select(spec => spec.SubscriptionId));
        Assert.Equal(50, client.LostSubscriptions()[0].CycleMs);
        // auto-reconnect stands down while lost subscriptions wait to be recreated
        client.AutoReconnect(true);

        Subscriptions.RestoreResult result = client.Resubscribe();
        Assert.Empty(result.Failed);
        long restored = result.Restored[id];
        Assert.Empty(client.LostSubscriptions());
        Assert.Equal(new byte[] {0, 5}, client.ReceiveSubscriptionNotification(restored, 5000).Values[1L]);
        client.WriteTag("DB6.count", new byte[] {0, 6});
        Assert.Equal(new byte[] {0, 6}, client.ReceiveSubscriptionNotification(restored, 5000).Values[1L]);
        // the callback followed the subscription to its new id
        Assert.Equal(4, seen.Count);
        Assert.Empty(client.Resubscribe().Restored);

        client.Reconnect();
        client.ForgetLostSubscriptions();
        Assert.Empty(client.LostSubscriptions());
    }

    [SkippableFact]
    public void AlarmsAgainstAnEmulatorWithoutAlarms() {
        // The emulator has no alarms and refuses alarm subscriptions (s7commplus server.py).
        using Emulator emulator = new Emulator("--browse");
        using Client client = emulator.Connect();
        Assert.Empty(client.ReadAlarms(null));
        S7CommPlusException e = Assert.ThrowsAny<S7CommPlusException>(() => client.CreateAlarmSubscription());
        Assert.Contains("Alarm subscription failed", e.Message);
        Assert.ThrowsAny<ArgumentException>(() => client.DeleteAlarmSubscription(1));
        // The session goes on, data subscriptions included.
        long id = client.SubscribeTags(new() {"DB6.count"});
        Assert.Equal(new byte[2], client.ReceiveSubscriptionNotification(id, 5000).Values[1L]);
    }

    private static void CpuControl(Client client) {
        Assert.Equal("RUN", client.GetCpuState());
        // The identification integration/emulator.py's s7commplus emulator reports.
        Assert.Equal(new PlcInfo.Identification("6ES7 215-1AG40-0XB0", "S C-EMULATOR0001", 5, "V4.2.0", "Plant", "Location",
            "2026-01-01 00:00", "Emulator", "PLC_1"), client.ReadIdentification());
        DateTimeOffset time = DateTimeOffset.Parse("2026-01-02T03:04:05.1234567Z", System.Globalization.CultureInfo.InvariantCulture);
        client.SetPlcTime(time);
        Assert.Equal(time, client.GetPlcTime());
        client.SetPlcOperatingState(PlcInfo.STOP, 5000);
        Assert.Equal("STOP", client.GetCpuState());
        client.SetPlcOperatingState(PlcInfo.RUN, 5000);
        Assert.Equal("RUN", client.GetCpuState());
        Assert.ThrowsAny<NotSupportedException>(() => client.SetPlcOperatingState(PlcInfo.RESET_RETENTIVE, 0));
        Assert.ThrowsAny<ArgumentException>(() => client.SetPlcOperatingState(9, 0));
    }

    [SkippableFact]
    public void CpuStateIdentificationAndClock() {
        using Emulator emulator = new Emulator();
        using Client client = emulator.Connect();
        CpuControl(client);
    }

    [SkippableFact]
    public void CpuStateIdentificationAndClockOnSessionKeyAndTls() {
        using (Emulator emulator = new Emulator("--sessionkey", "00:0448ACCBD5A0BFD2")) {
            using Client client = emulator.Connect();
            CpuControl(client);
        }
        using (Emulator emulator = new Emulator("--version", "2", "--tls")) {
            using Client client = emulator.Connect();
            CpuControl(client);
        }
    }

    [SkippableFact]
    public void SessionKeyS71200() {
        using Emulator emulator = new Emulator("--sessionkey", "01:BD426B091F08731A");
        using Client client = emulator.Connect();
        Assert.True(client.Connection().SessionKeyActive());
        Assert.Equal("01:BD426B091F08731A", client.Connection().SessionKeyFingerprint());
        ReadAndWrite(client);
        Assert.True(client.ListDatablocks().Count >= 3);
    }

    [SkippableFact]
    public void SessionKeyS71500WithFragments() {
        using Emulator emulator = new Emulator("--sessionkey", "00:0448ACCBD5A0BFD2", "--max-pdu", "64");
        using Client client = emulator.Connect();
        Assert.True(client.Connection().SessionKeyActive());
        Assert.Equal(256, client.DbRead(3, 0, 256).Length);
        ReadAndWrite(client);
        Assert.True(client.ListDatablocks().Count >= 3);
    }

    [SkippableFact]
    public void SessionKeyRenewal() {
        using Emulator emulator = new Emulator("--sessionkey", "01:BD426B091F08731A");
        using Client client = emulator.Connect();
        client.Connection().RenewSessionKey();
        ReadAndWrite(client);
        client.Connection().RenewSessionKey();
        ReadAndWrite(client);
    }

    [SkippableFact]
    public void SessionKeyLegitimation() {
        using Emulator emulator = new Emulator("--sessionkey", "01:BD426B091F08731A");
        using Client client = emulator.Connect("secret");
        Assert.True(client.Connection().SessionKeyActive());
        ReadAndWrite(client);
    }

    [SkippableFact]
    public void UnadvertisedS71500KeyIsProbed() {
        using Emulator emulator = new Emulator("--sessionkey", "00:181B7B0847D11694", "--advertise", "none", "--device",
            "1;6ES7 512-1SK01-0AB0 ;V1.8");
        using Client client = emulator.Connect();
        Assert.True(client.Connection().SessionKeyActive());
        Assert.Equal("00:181B7B0847D11694", client.Connection().SessionKeyFingerprint());
        ReadAndWrite(client);
    }

    /// <summary>A CPU 1215C on FW V4.0 advertises no key and verifies frames with the key inside the blob.</summary>
    [SkippableFact]
    public void UnadvertisedS71200KeyIsProbedAndTheBlobKeySigns() {
        using Emulator emulator = new Emulator("--sessionkey", "01:BD426B091F08731A", "--advertise", "none", "--blob-key-signs",
            "--device", "1;6ES7 215-1HG40-0XB0 ;V4.0");
        using Client client = emulator.Connect();
        Assert.Equal("01:BD426B091F08731A", client.Connection().SessionKeyFingerprint());
        ReadAndWrite(client);
    }

    /// <summary>A CPU 1512SP F-1 PN FW V1.8.4 closes the connection on the first family-00 key and accepts the second.</summary>
    [SkippableFact]
    public void ProbeReconnectsAfterAResetAndTriesTheNextKey() {
        using Emulator emulator = new Emulator("--sessionkey", "00:181B7B0847D11694", "--advertise", "none", "--reset-wrong-key",
            "--device", "1;6ES7 512-1SK01-0AB0 ;V1.8");
        using Client client = emulator.Connect();
        Assert.Equal("00:181B7B0847D11694", client.Connection().SessionKeyFingerprint());
        Assert.Equal(Protocol.V2, client.Connection().QualifierVersion());
        ReadAndWrite(client);
    }

    /// <summary>The emulator arguments of a plain, a SessionKey and a TLS session.</summary>
    public static readonly TheoryData<string> SessionKinds = new() {
        "", "--sessionkey 00:0448ACCBD5A0BFD2", "--version 2 --tls",
    };

    private static Emulator Browsing(string kind) =>
        new((kind + " --browse").Split(' ', StringSplitOptions.RemoveEmptyEntries));

    [SkippableTheory]
    [MemberData(nameof(SessionKinds))]
    public void AnIdleNotificationWaitKeepsTheSession(string kind) {
        using Emulator emulator = Browsing(kind);
        using Client client = emulator.Connect();
        long id = client.CreateSubscription(new() {Subscriptions.Item.Of(client.ResolveTag("DB6.count"))}, 50, 3, 2, 20);
        client.ReceiveSubscriptionNotification(id, 5000);
        for (byte i = 1; i <= 2; i++) {
            Assert.Throws<S7CommPlusException.TimeoutException>(() => client.ReceiveSubscriptionNotification(id, 200));
            Assert.True(client.Connected());
            client.WriteTag("DB6.count", new byte[] {0, i});
            Assert.Equal(new byte[] {0, i}, client.ReceiveSubscriptionNotification(id, 5000).Values[1L]);
        }
    }

    [SkippableTheory]
    [MemberData(nameof(SessionKinds))]
    public void RequestsRunDuringANotificationWait(string kind) {
        using Emulator emulator = Browsing(kind);
        using Client client = emulator.Connect();
        Connection connection = client.Connection();
        long id = client.CreateSubscription(new() {Subscriptions.Item.Of(client.ResolveTag("DB6.count"))}, 50, 3, 2, 20);
        client.ReceiveSubscriptionNotification(id, 5000);
        Task<byte[]> waiting = Task.Run(() => connection.ReceiveNotification(20_000));
        Stopwatch clock = Stopwatch.StartNew();
        for (int i = 0; i < 20; i++) {
            Assert.Equal(Range(2, 6), client.DbRead(1, 2, 4));
        }
        Assert.False(waiting.IsCompleted);
        client.WriteTag("DB6.count", new byte[] {0, 9});
        Assert.True(waiting.Wait(10_000));
        Assert.Equal(id, Subscriptions.SubscriptionId(waiting.Result));
        Assert.True(clock.ElapsedMilliseconds < 15_000);

        waiting = Task.Run(() => connection.ReceiveNotification(Timeout.Infinite));
        Thread.Sleep(100);
        client.Close();
        AggregateException e = Assert.Throws<AggregateException>(() => waiting.Wait(10_000));
        Assert.IsType<S7CommPlusException.ConnectionLostException>(e.InnerException);
    }

    [SkippableFact]
    public void AnyQueuedNotificationIsReturnedWithoutAnId() {
        using Emulator emulator = Browsing("");
        using Client client = emulator.Connect();
        long first = client.SubscribeTags(new() {"DB6.count"});
        long second = client.SubscribeTags(new() {"DB6.total"});
        // waiting for the second queues what comes for the first
        client.ReceiveSubscriptionNotification(second, 5000);
        Assert.Equal(first, client.ReceiveSubscriptionNotification(null, 5000).SubscriptionId);
    }

    [SkippableFact]
    public void ASystemEventDuringANotificationWaitIsSkipped() {
        using Emulator emulator = Browsing("");
        using Relay relay = new Relay(emulator.port);
        using Client client = new Client();
        client.Connect("127.0.0.1", relay.Port, emulator.Options());
        relay.Inject(ByteWriter.Concat(new byte[] {0x72, 0xfe, 0, 16}, new byte[16]));
        Assert.Throws<S7CommPlusException.TimeoutException>(() => client.Connection().ReceiveNotification(300));
        Assert.Equal(Range(2, 6), client.DbRead(1, 2, 4));
    }

    [SkippableTheory]
    [InlineData("")]
    [InlineData("--version 2 --tls")]
    public void AStreamOutOfStepClosesTheSession(string kind) {
        using Emulator emulator = Browsing(kind);
        using Relay relay = new Relay(emulator.port);
        using Client client = new Client();
        client.Connect("127.0.0.1", relay.Port, emulator.Options());
        // no S7CommPlus frame header; no TLS record either
        relay.InjectBeforeReply(new byte[] {0x55, 0x55, 0x55, 0x55, 0x55, 0x55, 0x55, 0x55});
        S7CommPlusException e = Assert.ThrowsAny<S7CommPlusException>(() => client.DbRead(1, 2, 4));
        Assert.Equal(kind != "", e is S7CommPlusException.ConnectionLostException);
        Assert.False(client.Connected());
        client.AutoReconnect(true).AutoReconnectMinInterval(TimeSpan.Zero);
        Assert.Equal(Range(2, 6), client.DbRead(1, 2, 4));
    }

    [SkippableFact]
    public void DatablockNumbersOutOfRangeAreRefused() {
        using Emulator emulator = new Emulator();
        using Client client = emulator.Connect();
        foreach (int db in new[] {-1, 0, 65536, 65536 + 7}) {
            Assert.Throws<ArgumentException>(() => client.DbWrite(db, 0, new byte[] {1}));
            Assert.Throws<ArgumentException>(() => client.DbRead(db, 0, 1));
        }
        Assert.Equal(new byte[4], client.DbRead(7, 0, 4));
    }

    [SkippableFact]
    public void ReconnectSendsThePasswordOfTheOptions() {
        using Emulator emulator = new Emulator("--sessionkey", "01:BD426B091F08731A");
        using Relay relay = new Relay(emulator.port);
        using Client client = new Client();
        Connection.Options options = emulator.Options().Password("secret");
        client.Connect("127.0.0.1", relay.Port, options);
        client.Reconnect();
        List<long> sent = relay.Sent();
        client.Connect("127.0.0.1", relay.Port, options.Password(""));
        long without = relay.Sent()[2];
        // the first connection also carried the DeleteObject that ended it
        Assert.True(sent[1] > without + 100, "reconnect sent " + sent[1] + " bytes, a connect without password " + without);
    }

    [SkippableFact]
    public void ReconnectUsesTheCredentialsThePlcAccepted() {
        using Emulator emulator = new Emulator("--version", "2", "--tls", "--device", NEW_DEVICE, "--protection-level", "4",
            "--password", "secret");
        using Client client = emulator.Connect();
        Assert.Throws<S7CommPlusException.AuthenticationException>(() => client.Authenticate("wrong", ""));
        client.Reconnect();
        Assert.Equal(4L, client.ProtectionLevel());
        client.Authenticate("secret", "");
        client.Reconnect();
        Assert.Equal(0L, client.ProtectionLevel());
    }

    [SkippableFact]
    public void ARefusedPasswordLeavesNoSessionOpen() {
        using Emulator emulator = new Emulator("--version", "2", "--tls", "--device", NEW_DEVICE, "--protection-level", "4",
            "--password", "secret");
        using Client client = new Client();
        Assert.Throws<S7CommPlusException.AuthenticationException>(
            () => client.Connect("127.0.0.1", emulator.port, emulator.Options(), "wrong", ""));
        Assert.False(client.Connected());
        Assert.Throws<S7CommPlusException.AuthenticationException>(client.Reconnect);
        Assert.False(client.Connected());
    }

    [SkippableFact]
    public void TlsWithACaChecksTheHostName() {
        using Emulator emulator = new Emulator("--version", "2", "--tls");
        using Client client = new Client();
        // the emulator's certificate names 127.0.0.1 only
        S7CommPlusException e = Assert.ThrowsAny<S7CommPlusException>(
            () => client.Connect("localhost", emulator.port, emulator.Options()));
        Assert.Contains("not for localhost", e.Message);
        client.Connect("127.0.0.1", emulator.port, emulator.Options());
        string pin = Convert.ToHexString(client.PeerCertificateFingerprint());
        client.Connect("localhost", emulator.port, new Connection.Options().Tls(new TlsOptions().PinnedFingerprint(pin)));
        Assert.True(client.Connected());
    }
}
