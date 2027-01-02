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

        /// <summary>Options for this emulator, or for a relay to it on another port.</summary>
        internal S7CommPlusClientOptions Options(string? password = null, string? username = null, int? port = null,
                bool autoReconnect = false, TimeSpan? autoReconnectMinInterval = null, bool autoRefreshTags = false,
                TimeSpan? requestTimeout = null, int maxRequestBytes = 1000, int maxItemsPerRequest = 20, TlsOptions? tls = null,
                uint? sessionRole = null) {
            return new S7CommPlusClientOptions {
                Port = port ?? this.port,
                Password = password,
                Username = username,
                ConnectTimeout = TimeSpan.FromSeconds(5),
                RequestTimeout = requestTimeout ?? TimeSpan.FromSeconds(5),
                Tls = tls ?? (certificate == null ? null : new TlsOptions {CaCertificateFile = certificate}),
                SessionKeyKey2ForTesting = KEY2,
                AutoReconnect = autoReconnect,
                AutoReconnectMinInterval = autoReconnectMinInterval ?? TimeSpan.Zero,
                AutoRefreshTags = autoRefreshTags,
                MaxRequestBytes = maxRequestBytes,
                MaxItemsPerRequest = maxItemsPerRequest,
                SessionRole = sessionRole,
            };
        }

        internal Task<S7CommPlusClient> ConnectAsync(string? password = null, string? username = null) {
            return ConnectAsync(Options(password, username));
        }

        internal static async Task<S7CommPlusClient> ConnectAsync(S7CommPlusClientOptions options) {
            S7CommPlusClient client = new("127.0.0.1", options);
            await client.ConnectAsync();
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

    private static readonly SubscriptionOptions FewCredits = new() {
        CycleTime = TimeSpan.FromMilliseconds(50), CreditLimit = 3, CreditStep = 2, QueueSize = 20,
    };

    private static byte[] Range(int from, int to) {
        byte[] bytes = new byte[to - from];
        for (int i = from; i < to; i++) {
            bytes[i - from] = (byte) i;
        }
        return bytes;
    }

    private static async Task ReadAndWrite(S7CommPlusClient client) {
        Assert.Equal(Range(0, 16), await client.ReadDbAsync(1, 0, 16));
        Assert.Equal(Range(2, 6), await client.ReadDbAsync(1, 2, 4));
        await client.WriteDbAsync(7, 0, new byte[] {1, 2, 3, 4});
        Assert.Equal(new byte[] {1, 2, 3, 4}, await client.ReadDbAsync(7, 0, 4));
        await client.WriteDbAsync(7, 1, new byte[] {9});
        Assert.Equal(new byte[] {1, 9, 3, 4}, await client.ReadDbAsync(7, 0, 4));
        IReadOnlyList<byte[]?> values = await client.ReadDbAsync([new DbRange(1, 4, 2), new DbRange(7, 0, 2)]);
        Assert.Equal(2, values.Count);
        Assert.Equal(new byte[] {4, 5}, values[0]);
        Assert.Equal(new byte[] {1, 9}, values[1]);
        await client.WriteDbAsync([new DbWrite(7, 0, new byte[] {0, 0}), new DbWrite(7, 2, new byte[] {7})]);
        Assert.Equal(new byte[] {0, 0, 7, 4}, await client.ReadDbAsync(7, 0, 4));
    }

    [SkippableFact]
    public async Task PlainV1Session() {
        using Emulator emulator = new Emulator();
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        Assert.Equal(Protocol.V1, client.InnerConnection.ProtocolVersion);
        Assert.False(client.InnerConnection.TlsActive);
        Assert.NotEqual(0, client.InnerConnection.SessionId);
        await ReadAndWrite(client);
    }

    [SkippableFact]
    public async Task LargeReadAcrossFragments() {
        using Emulator emulator = new Emulator("--max-pdu", "64");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        Assert.Equal(Range(0, 256), await client.ReadDbAsync(3, 0, 256));
        await ReadAndWrite(client);
    }

    [SkippableFact]
    public async Task ListsDatablocks() {
        using Emulator emulator = new Emulator();
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        List<int> numbers = new();
        foreach (ProgramObject block in await client.GetDataBlocksAsync()) {
            Assert.True(block.IsDataBlock);
            numbers.Add(block.Number!.Value);
        }
        Assert.True(new[] {1, 3, 7}.All(numbers.Contains), string.Join(",", numbers));
    }

    [SkippableFact]
    public async Task MissingDatablockFails() {
        using Emulator emulator = new Emulator();
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        await Assert.ThrowsAnyAsync<S7CommPlusException>(() => client.ReadDbAsync(99, 0, 4));
        // The session survives the failed read.
        Assert.Equal(Range(0, 4), await client.ReadDbAsync(1, 0, 4));
    }

    [SkippableFact]
    public async Task TlsV2Session() {
        using Emulator emulator = new Emulator("--version", "2", "--tls");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        Assert.True(client.InnerConnection.TlsActive);
        Assert.Equal(Protocol.V2, client.InnerConnection.ProtocolVersion);
        await ReadAndWrite(client);
    }

    [SkippableFact]
    public async Task TlsSessionWithFragmentedReplies() {
        using Emulator emulator = new Emulator("--version", "2", "--tls", "--max-pdu", "64");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        Assert.True(client.InnerConnection.TlsActive);
        Assert.Equal(256, (await client.ReadDbAsync(3, 0, 256)).Length);
        await ReadAndWrite(client);
    }

    [SkippableFact]
    public async Task LegacyLegitimation() {
        using Emulator emulator = new Emulator("--version", "2", "--tls", "--device", LEGACY_DEVICE, "--protection-level", "3",
            "--password", "secret");
        await using (S7CommPlusClient client = await emulator.ConnectAsync()) {
            Assert.Equal(ProtectionLevel.HmiAccess, client.ProtectionLevel);
            await Assert.ThrowsAsync<S7CommPlusAuthenticationException>(() => client.AuthenticateAsync("wrong", ""));
            Assert.Equal(ProtectionLevel.HmiAccess, client.ProtectionLevel);
            await client.AuthenticateAsync("secret", "");
            Assert.Equal(ProtectionLevel.None, client.ProtectionLevel);
            Assert.Equal(Range(2, 6), await client.ReadDbAsync(1, 2, 4));
        }
        await using (S7CommPlusClient client = await emulator.ConnectAsync("secret")) {
            Assert.Equal(ProtectionLevel.None, client.ProtectionLevel);
        }
    }

    [SkippableFact]
    public async Task NewLegitimation() {
        foreach (string username in new[] {"", "admin"}) {
            using Emulator emulator = new Emulator("--version", "2", "--tls", "--device", NEW_DEVICE, "--protection-level", "4",
                "--password-hex", ByteWriter.Hex(Encoding.UTF8.GetBytes("sécret")), "--username", username);
            await using (S7CommPlusClient client = await emulator.ConnectAsync()) {
                Assert.Equal(ProtectionLevel.NoAccess, client.ProtectionLevel);
                await client.AuthenticateAsync("sécret", username);
                Assert.Equal(ProtectionLevel.None, client.ProtectionLevel);
            }
            await using (S7CommPlusClient client = await emulator.ConnectAsync()) {
                await Assert.ThrowsAsync<S7CommPlusAuthenticationException>(() => client.AuthenticateAsync("wrong", username));
                Assert.Equal(ProtectionLevel.NoAccess, client.ProtectionLevel);
            }
        }
    }

    [SkippableFact]
    public async Task TlsChecksThePinnedFingerprint() {
        using Emulator emulator = new Emulator("--version", "2", "--tls");
        string wrong = string.Concat(Enumerable.Repeat("00", 32));
        S7CommPlusException e = await Assert.ThrowsAnyAsync<S7CommPlusException>(
            () => Emulator.ConnectAsync(emulator.Options(tls: new TlsOptions {CertificateFingerprint = wrong})));
        Assert.Contains("fingerprint", e.Message);
    }

    private static string BrowseLine(Tag tag) {
        string dims = string.Join(",", tag.ArrayDimensions.Select(d => d.LowerBound + ":" + d.Length));
        return string.Join("\t", tag.Name, tag.AccessSequence, tag.DataType, tag.OptimizedOffset, tag.OptimizedBitOffset, tag.StandardOffset,
            tag.StandardBitOffset, tag.SymbolCrc, tag.StringLength, dims);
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
    public async Task BrowseMatchesPython() {
        using Emulator emulator = new Emulator("--browse");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        IReadOnlyList<Tag> tags = await client.BrowseAsync();
        List<string> names = tags.Select(tag => tag.Name).ToList();
        List<string> theirs = PythonBrowse(emulator.port, "--read", names);
        int separator = theirs.IndexOf("--");
        TestAssert.Lines(theirs.GetRange(0, separator), tags.Select(BrowseLine), "browse");
        Assert.True(tags.Count > 70, "browse listed " + tags.Count + " tags");
        Assert.True(names.Contains("DB41.aBool2d[2,4]") && names.Contains("DB6.wide"));

        List<string> ourValues = (await client.ReadTagsAsync(names)).Select(value => value == null ? "-" : ByteWriter.Hex(value)).ToList();
        TestAssert.Lines(theirs.GetRange(separator + 1, theirs.Count - separator - 1), ourValues, "values");
    }

    /// <summary>The values Python's read_values gives for names, in value_text.py's form.</summary>
    private static List<string> PythonValues(int port, List<string> names) {
        List<string> lines = PythonBrowse(port, "--values", names);
        int separator = lines.IndexOf("--");
        return lines.GetRange(separator + 1, lines.Count - separator - 1);
    }

    private static List<string> Texts(IReadOnlyList<object> values) => values.Select(ValueText.Text).ToList();

    [SkippableFact]
    public async Task TypedValuesMatchPython() {
        using Emulator emulator = new Emulator("--browse");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        // The emulator serves only some of DB41's members: take the top-level names whose
        // leaves all read, and DB6 as a whole.
        IReadOnlyList<Tag> tags = await client.BrowseAsync();
        IReadOnlyList<byte[]?> raws = await client.ReadTagsAsync(tags.Select(tag => tag.Name).ToList());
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
        TestAssert.Lines(PythonValues(emulator.port, names), Texts(await client.ReadValuesAsync(names)), "read_values");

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
        await client.WriteValuesAsync(writes);
        List<string> written = writes.Keys.ToList();
        List<string> ours = Texts(await client.ReadValuesAsync(written));
        TestAssert.Lines(PythonValues(emulator.port, written), ours, "written");
        Assert.Equal(new List<string> {"f:c004000000000000", "true", "\"gr\\u00fc\\u00dfe\"", "\"\\u4e2d\\u6587 text\"",
            "18446744073709551615", "-123", "[[true,false,true,false,true],[false,false,false,false,false],"
            + "[true,true,true,true,true]]"}, ours.GetRange(0, 7));
        Assert.Matches("^\\[(true|false),(true|false),(true|false),true,(true|false),(true|false),"
            + "(true|false),(true|false),(true|false),true\\]$", ours[7]);

        await Assert.ThrowsAnyAsync<ArgumentException>(() => client.WriteValueAsync("DB6.count", 40000));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => client.WriteValueAsync("DB41.aBool", new List<object> {true}));
        await Assert.ThrowsAnyAsync<S7CommPlusException>(() => client.ReadValueAsync("DB6.missing"));
        Assert.Equal(-123L, await client.ReadValueAsync("DB6.count"));
    }

    [SkippableFact]
    public async Task CommentsMatchPython() {
        using Emulator emulator = new Emulator("--comments");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        Comments comments = await client.GetCommentsAsync();
        List<string> ours = new() {"present\t" + string.Join(",", comments.Languages)};
        foreach (string name in comments.Keys.OrderBy(k => k, StringComparer.Ordinal)) {
            ours.Add(name + "\t" + string.Join(",", comments.GetTexts(name).Keys) + "\t" + comments[name]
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
    public async Task BlockPropertiesMatchPython() {
        using Emulator emulator = new Emulator("--browse");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        List<string> ours = new();
        foreach (int number in new[] {1, 6, 41}) {
            long rid = Protocol.Ids.DB_ACCESS_AREA_BASE | (long) number;
            byte[] reply = await client.InnerConnection.SendRequestAsync(Protocol.Function.EXPLORE,
                Requests.ExplorePayload(rid, BlockPropertiesReply.ATTRIBUTES), 5, default);
            BlockPropertiesReply raw = BlockPropertiesReply.Parse(reply, rid);
            ours.AddRange(BlockPropertiesTest.Lines(raw));
            BlockProperties properties = await client.GetBlockPropertiesAsync(number);
            Assert.Equal((raw.Name, number, BlockType.DataBlock, raw.DbKind),
                (properties.Name, properties.Number, properties.BlockType, properties.DbKind));
            ours.Add("");
        }
        TestAssert.Lines(RunPython("block_props.py", emulator.port.ToString(), "1", "6", "41"), ours, "block properties");
        Assert.Contains("number\t6", ours);

        ProgramObject first = (await client.GetDataBlocksAsync())[0];
        Assert.Equal((await client.GetBlockPropertiesAsync(first.Name)).Number, first.Number);
        await Assert.ThrowsAnyAsync<S7CommPlusException>(() => client.GetBlockPropertiesAsync("NoSuchBlock"));
        await Assert.ThrowsAnyAsync<S7CommPlusException>(() => client.GetBlockPropertiesAsync(60, BlockType.FunctionBlock));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => client.GetBlockPropertiesAsync(0));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => client.GetBlockPropertiesAsync(1, (BlockType) 9));
        await Assert.ThrowsAnyAsync<S7CommPlusReturnValueException>(() => client.GetBlockPropertiesAsync(999));
    }

    // The key of an S7-1200: with one of an S7-1500 the emulator puts the IntegrityId of a DeleteObject
    // reply before the ReturnValue, which a CPU 1512SP F-1 PN does not (s7commplus _integrity_id_follows_body).
    public static TheoryData<string> Sessions => new() {"", "--sessionkey 01:BD426B091F08731A", "--version 2 --tls"};

    private static Emulator SessionEmulator(string arguments) {
        return new Emulator([.. arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries), "--browse"]);
    }

    private static string Row(params object?[] fields) {
        return string.Join("\t", fields.Select(field => field switch {
            null => "-",
            byte[] bytes => bytes.Length == 0 ? "-" : ByteWriter.Hex(bytes),
            bool flag => flag ? "yes" : "no",
            _ => field.ToString()!.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\n", "\\n").Replace("\r", "\\r"),
        }));
    }

    private static IEnumerable<string> Fields(params (string Name, object? Value)[] fields) {
        return fields.Where(field => field.Value != null)
                .Select(field => field.Name + " " + (field.Value is TimeSpan time ? time.Ticks * 100 : field.Value));
    }

    private static IEnumerable<string> TextListRows(TextLists lists) {
        return lists.Names.Select(name => Row("name", name.Key, name.Value))
                .Concat(lists.Lists.SelectMany(list => list.Texts.Select(text => Row(list.Number, list.Language, text.Key, text.Value))));
    }

    /// <summary>The lines of integration/program_info.py.</summary>
    private static async Task<List<string>> ProgramInfo(S7CommPlusClient client) {
        List<string> output = ["[languages]"];
        output.AddRange((await client.GetLanguagesAsync()).Select(language => language.ToString()));
        output.Add("[text-lists]");
        output.AddRange(TextListRows(await client.GetTextListsAsync()));
        output.Add("[text-lists 1033]");
        output.AddRange(TextListRows(await client.GetTextListsAsync([1033])));
        output.Add("[alarm-texts]");
        foreach (ConfiguredAlarm alarm in await client.GetAlarmTextsAsync()) {
            List<(string Kind, string Text)> texts = [("info", alarm.Texts.InfoText), ("alarm", alarm.Texts.Text)];
            texts.AddRange(alarm.Texts.AdditionalTexts.Select((text, i) => ("additional" + (i + 1), text)));
            output.AddRange(texts.Where(text => text.Text.Length != 0)
                    .Select(text => Row(alarm.CpuAlarmId, alarm.Language, text.Kind, text.Text)));
        }
        output.Add("[alarm-classes]");
        foreach (AlarmClass c in await client.GetAlarmClassesAsync()) {
            output.Add(Row("class", c.Id, c.Name, c.Priority, c.Acknowledge));
            output.AddRange(c.DisplayNames.Select(name => Row("display-name", c.Id, name.Key, name.Value)));
            output.AddRange(c.ShortNames.Select(name => Row("short-name", c.Id, name.Key, name.Value)));
        }
        output.Add("[limits]");
        CommunicationLimits limits = await client.GetCommunicationLimitsAsync();
        output.AddRange(Fields(("tags-per-read", limits.TagsPerRead), ("tags-per-write", limits.TagsPerWrite),
                ("subscriptions", limits.Subscriptions), ("subscriptions-free", limits.SubscriptionsFree),
                ("subscribed-tags", limits.SubscribedTags), ("subscribed-tags-free", limits.SubscribedTagsFree),
                ("subscription-memory", limits.SubscriptionMemory), ("subscription-memory-free", limits.SubscriptionMemoryFree)));
        output.Add("[station-name]");
        output.Add(await client.GetStationNameAsync() ?? "");
        output.Add("[network-parameters]");
        NetworkParameters network = await client.GetNetworkParametersAsync();
        output.AddRange([$"address {network.Address}", $"mask {network.SubnetMask}", $"router {network.Router}",
            $"device-name {network.DeviceName}"]);
        output.Add("[cycle-time]");
        CycleTime cycle = await client.GetCycleTimeAsync();
        output.AddRange(Fields(("current", cycle.Current), ("shortest", cycle.Shortest), ("longest", cycle.Longest),
                ("minimum", cycle.Minimum), ("monitoring", cycle.Monitoring)));
        output.Add("[memory-usage]");
        MemoryUsage memory = await client.GetMemoryUsageAsync();
        output.AddRange(new[] {("load", memory.Load), ("work", memory.Work), ("code", memory.Code), ("data", memory.Data), ("retain", memory.Retain)}
                .Where(area => area.Item2 != null).Select(area => $"{area.Item1} {area.Item2!.Total} {area.Item2.Used}"));
        output.Add("[program-structure]");
        ProgramStructure structure = await client.GetProgramStructureAsync();
        output.AddRange(structure.Blocks.Select(b => Row("block", b.RelationId, b.BlockType, b.Number, b.Name, b.Subtype, b.Language,
                b.Modified, string.Join("/", b.Folder))));
        output.AddRange(structure.TagTables.Select(table => Row("tag-table", table.Name, table.Modified, string.Join("/", table.Folder))));
        output.Add("[tag-details]");
        output.AddRange((await client.BrowseAsync()).Select(tag => Row(tag.Name, tag.Retain, tag.Accessible, tag.Writable, tag.Visible)));
        output.Add("[snapshot 1]");
        DataBlockSnapshot snapshot = await client.TakeSnapshotAsync(1);
        output.AddRange([$"type-info 0x{snapshot.TypeInfoRid:X}", $"layout-stamp 0x{snapshot.LayoutStamp:X}",
            "classic " + Row(snapshot.Classic), "retain " + Row(snapshot.Retain), "volatile " + Row(snapshot.Volatile)]);
        output.Add("[stored-traces]");
        output.AddRange((await client.GetStoredTracesAsync(true)).Select(t => Row($"0x{t.ObjectId:X}", t.Name, t.Activated, t.Saved,
                t.SequenceNumber, t.BufferSize, t.Request, t.Trigger, t.Interpretation, t.Samples)));
        output.Add("[traces]");
        Assert.Empty(await client.GetTracesAsync(true));
        output.Add("[alarm-messages]");
        return output;
    }

    [SkippableFact]
    public async Task ProgramAndCpuMatchPython() {
        using Emulator emulator = new Emulator("--browse");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        List<string> theirs = RunPython("program_info.py", emulator.port.ToString());
        foreach (string part in new[] {"languages", "text-lists", "alarm-texts", "limits", "program-structure", "stored-traces"}) {
            Assert.False(theirs[theirs.IndexOf("[" + part + "]") + 1].StartsWith('['), "the emulator has no " + part);
        }
        // A TimeSpan counts in 100 ns.
        IEnumerable<string> rounded = theirs.Select(line => Regex.Replace(line, "^((?:current|shortest|longest|minimum|monitoring) \\d+)\\d\\d$", "${1}00"));
        TestAssert.Lines(rounded, await ProgramInfo(client), "program info");
        Assert.Empty(await client.GetAlarmsAsync(null, await client.GetTextListsAsync()));
    }

    [SkippableTheory]
    [MemberData(nameof(Sessions))]
    public async Task ProgramAndCpuOnEverySession(string arguments) {
        List<string> plain;
        using (Emulator emulator = SessionEmulator("")) {
            await using S7CommPlusClient client = await emulator.ConnectAsync();
            plain = await ProgramInfo(client);
        }
        using (Emulator emulator = SessionEmulator(arguments)) {
            await using S7CommPlusClient client = await emulator.ConnectAsync();
            TestAssert.Lines(plain, await ProgramInfo(client), "program info");
            await TraceJobs(client);
        }
    }

    private static async Task TraceJobs(S7CommPlusClient client) {
        TraceJob job = new("Motor", [1], [2], [3], 300);
        uint id = await client.CreateTraceAsync(job);
        await client.SetTraceEnabledAsync(id, false);
        Assert.False((await client.GetTracesAsync())[0].Enabled);
        await client.SetTraceEnabledAsync(id, true);
        Trace trace = Assert.Single(await client.GetTracesAsync(true));
        Assert.Equal((id, "Motor", true, true, 300UL, true),
                (trace.ObjectId, trace.Name, trace.Enabled, trace.Permanent, trace.BufferSize, trace.IsCompleted));
        Assert.Equal([job.Request, job.Trigger, job.Interpretation], new[] {trace.Request, trace.Trigger, trace.Interpretation});
        Assert.Equal(new byte[] {0, 1, 2, 3}, trace.Samples);
        Assert.Contains("has no trace", (await Assert.ThrowsAnyAsync<S7CommPlusException>(() => client.DeleteTraceAsync(1))).Message);
        await Assert.ThrowsAnyAsync<S7CommPlusException>(() => client.DeleteStoredTraceAsync(id));
        await client.DeleteTraceAsync(id);
        Assert.Empty(await client.GetTracesAsync());
        await client.DeleteStoredTraceAsync(0x71000002);
        Assert.Empty(await client.GetStoredTracesAsync());
        await Assert.ThrowsAnyAsync<ArgumentException>(() => client.CreateTraceAsync(job with {Trigger = []}));
    }

    [SkippableTheory]
    [MemberData(nameof(Sessions))]
    public async Task BlockWatchReports(string arguments) {
        TimeSpan wait = TimeSpan.FromSeconds(5);
        using Emulator emulator = SessionEmulator(arguments);
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        uint id = await client.CreateBlockWatchAsync("Watch", [1], [2]);
        uint tags = await client.SubscribeAsync(["DB6.count"], FewCredits);
        await client.ReceiveNotificationAsync(tags, wait);
        for (uint number = 1; number <= 2; number++) {
            BlockWatchResult result = await client.ReceiveBlockWatchResultAsync(id, wait);
            Assert.Equal((id, number, true), (result.WatchId, result.SequenceNumber, result.Enabled));
            Assert.Equal("800000010000000200000000", ByteWriter.Hex(result.Data));
            Assert.Equal(new WatchPoint(1, true), result.WatchPointAt(0));
            Assert.Equal(new WatchPoint(2, false), result.WatchPointAt(4));
            Assert.Equal(new WatchPoint(0, null), result.WatchPointAt(8));
            Assert.Throws<ArgumentOutOfRangeException>(() => result.WatchPointAt(9));
        }
        // A report that arrives while another subscription is waited for is kept.
        await client.WriteValueAsync("DB6.count", 7);
        await client.ReceiveNotificationAsync(tags, wait);
        Assert.Equal(3U, (await client.ReceiveBlockWatchResultAsync(id, wait)).SequenceNumber);
        await client.DeleteBlockWatchAsync(id);
        await Assert.ThrowsAnyAsync<ArgumentException>(() => client.ReceiveBlockWatchResultAsync(id, TimeSpan.FromMilliseconds(10)));
        await client.UnsubscribeAsync(tags);
        Assert.Equal(4, (await client.ReadDbAsync(1, 0, 4)).Length);
    }

    [SkippableTheory]
    [MemberData(nameof(Sessions))]
    public async Task SnapshotsLoadWithSessionRole1(string arguments) {
        using Emulator emulator = SessionEmulator(arguments);
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        DataBlockSnapshot snapshot = await client.TakeSnapshotAsync(1);
        byte[] before = await client.ReadDbAsync(1, 0, 16);
        await client.WriteDbAsync(1, 0, new byte[] {0xa1, 0xa2});
        byte[] changed = await client.ReadDbAsync(1, 0, 16);
        Assert.Contains("session role 1", (await Assert.ThrowsAsync<S7CommPlusReturnValueException>(() => client.LoadSnapshotAsync(snapshot))).Message);

        await using S7CommPlusClient engineering = await Emulator.ConnectAsync(emulator.Options(sessionRole: 1));
        await Assert.ThrowsAnyAsync<S7CommPlusException>(() => engineering.LoadSnapshotAsync(snapshot with {LayoutStamp = 1}));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => engineering.LoadSnapshotAsync(snapshot with {Classic = new byte[2000]}));
        Assert.Equal(changed, await client.ReadDbAsync(1, 0, 16));
        await engineering.LoadSnapshotAsync(snapshot);
        Assert.Equal(before, await client.ReadDbAsync(1, 0, 16));
        await engineering.ResetToStartValuesAsync(1);
        await engineering.LoadSnapshotAsync(snapshot);
        Assert.Equal(before, await client.ReadDbAsync(1, 0, 16));
    }

    [SkippableFact]
    public async Task FindsBlocks() {
        using Emulator emulator = new Emulator("--browse");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        ProgramObject block = (await client.GetDataBlocksAsync())[0];
        Assert.Equal((BlockType.DataBlock, false), (block.BlockType, block.IsFailsafe));
        Assert.Equal(block.RelationId, await client.FindBlockAsync(block.Name));
        Assert.Equal(0x8a0e0006U, await client.FindBlockAsync(6));
        await Assert.ThrowsAnyAsync<S7CommPlusException>(() => client.FindBlockAsync("NoSuchBlock", BlockType.FunctionBlock));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => client.FindBlockAsync("Main", (BlockType) 9));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => client.FindBlockAsync(0));
    }

    [SkippableFact]
    public async Task WriteTagsRoundTrip() {
        using Emulator emulator = new Emulator("--browse");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        Tag count = await client.GetTagAsync("DB6.count");
        Assert.Equal("INT", count.DataType);
        Assert.Equal(0x8a0e0006U, count.AccessArea);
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
        await client.WriteTagsAsync(values);
        foreach (KeyValuePair<string, byte[]> entry in values) {
            TestAssert.Equal(entry.Value, await client.ReadTagAsync(entry.Key), entry.Key);
        }
        Assert.Equal(new byte[] {0xff, 0x9c}, await client.ReadDbAsync(6, 790, 2));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => client.WriteTagAsync("DB6.count", new byte[] {1}));
        await Assert.ThrowsAnyAsync<S7CommPlusException>(() => client.ReadTagAsync("DB6.missing"));
    }

    /// <summary>Subscribes to DB6.count with 3 credits (step 2), so later changes need credit frames to arrive.</summary>
    private static async Task SubscriptionDeliversChanges(S7CommPlusClient client) {
        uint id = await client.SubscribeAsync([SubscriptionItem.FromTag(await client.GetTagAsync("DB6.count"))], FewCredits);
        SubscriptionNotification first = await client.ReceiveNotificationAsync(id, TimeSpan.FromMilliseconds(5000));
        Assert.Equal(id, first.SubscriptionId);
        Assert.Equal(new byte[] {0, 0}, first.Values[1]);
        for (int i = 1; i <= 8; i++) {
            byte[] value = {0, (byte) i};
            await client.WriteTagAsync("DB6.count", value);
            SubscriptionNotification n = await client.ReceiveNotificationAsync(id, TimeSpan.FromMilliseconds(5000));
            TestAssert.Equal(value, n.Values[1], "change " + i);
        }
        Assert.Equal(0, client.GetSubscriptionDiagnostics(id).Missed);
        await client.UnsubscribeAsync(id);
        await Assert.ThrowsAnyAsync<ArgumentException>(() => client.UnsubscribeAsync(id));
        uint again = await client.SubscribeAsync(["DB6.total"]);
        Assert.Equal(new byte[4], (await client.ReceiveNotificationAsync(again, TimeSpan.FromMilliseconds(5000))).Values[1]);
    }

    [SkippableFact]
    public async Task Subscription() {
        using Emulator emulator = new Emulator("--browse");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        await SubscriptionDeliversChanges(client);
    }

    [SkippableFact]
    public async Task SubscriptionOnSessionKeySession() {
        using Emulator emulator = new Emulator("--sessionkey", "00:0448ACCBD5A0BFD2", "--browse");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        Assert.True(client.InnerConnection.SessionKeyActive);
        await SubscriptionDeliversChanges(client);
    }

    [SkippableFact]
    public async Task SubscriptionOnTls() {
        using Emulator emulator = new Emulator("--version", "2", "--tls", "--browse");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        await SubscriptionDeliversChanges(client);
    }

    /// <summary>The lines integration/session_info.py prints for this client's session.</summary>
    private static List<string> SessionInfo(S7CommPlusClient client) {
        OmsVersion? oms = client.OmsVersion;
        DeviceInfo? info = client.DeviceInfo;
        return new List<string> {
            "protocol_version\t" + client.ProtocolVersion,
            "tls_active\t" + (client.IsTlsActive ? "true" : "false"),
            "secured_session\t" + (client.IsSecuredSession ? "true" : "false"),
            "server_session_roles\t" + (client.SessionRoles?.ToString() ?? "-"),
            "session_oms_version\t" + (oms == null ? "-" : oms.Project == null ? oms.System.ToString() : oms.System + "," + oms.Project),
            "device_info\t" + (info == null ? "-" : string.Join(",", info.DeviceString, info.OrderNumber, info.Firmware,
                info.Name ?? "-", info.Family ?? "-")),
            "session_key_fingerprint\t" + (client.SessionKeyFingerprint ?? "-"),
        };
    }

    [SkippableFact]
    public async Task SessionInfoMatchesPython() {
        foreach (string[] arguments in new[] {
                new string[0], new[] {"--device", "1;6ES7 512-1SK01-0AB0;V1.8"}, new[] {"--version", "2", "--tls"}}) {
            using Emulator emulator = new Emulator(arguments);
            await using S7CommPlusClient client = await emulator.ConnectAsync();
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
        await using S7CommPlusClient unconnected = new("127.0.0.1");
        Assert.Equal(0U, unconnected.SessionId);
        Assert.Equal(0, unconnected.ProtocolVersion);
        Assert.Null(unconnected.DeviceInfo);
        Assert.Null(unconnected.OmsVersion);
    }

    [SkippableFact]
    public async Task PeerCertificateFingerprintPinsTheCertificate() {
        using (Emulator emulator = new Emulator("--version", "2", "--tls")) {
            string? fingerprint;
            await using (S7CommPlusClient client = await emulator.ConnectAsync()) {
                fingerprint = client.CertificateFingerprint;
                using X509Certificate2 certificate = X509Certificate2.CreateFromPem(File.ReadAllText(emulator.certificate!));
                Assert.Equal(Convert.ToHexString(SHA256.HashData(certificate.RawData)), fingerprint);
            }
            await using S7CommPlusClient pinned = await Emulator.ConnectAsync(emulator.Options(
                tls: new TlsOptions {CertificateFingerprint = fingerprint}));
            Assert.Equal(fingerprint, pinned.CertificateFingerprint);
        }
        using (Emulator emulator = new Emulator()) {
            await using S7CommPlusClient client = await emulator.ConnectAsync();
            Assert.Null(client.CertificateFingerprint);
        }
    }

    [SkippableFact]
    public async Task SessionKeySessionReportsItsFingerprint() {
        using Emulator emulator = new Emulator("--sessionkey", "00:0448ACCBD5A0BFD2");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        Assert.Equal("00:0448ACCBD5A0BFD2", client.SessionKeyFingerprint);
        Assert.NotEqual(0U, client.SessionId);
    }

    [SkippableFact]
    public async Task RefreshCachesWhenTheProgramChanges() {
        using Emulator emulator = new Emulator("--browse");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        Assert.True(await client.RefreshTagsIfProgramChangedAsync()); // without a catalog it browses one
        Assert.False(await client.RefreshTagsIfProgramChangedAsync());
        emulator.Command("add-db 9 16");
        Assert.True(await client.RefreshTagsIfProgramChangedAsync());
        Assert.False(await client.RefreshTagsIfProgramChangedAsync());
    }

    [SkippableFact]
    public async Task RefreshCachesWithoutTypeInfoTimes() {
        using Emulator emulator = new Emulator("--browse", "--no-type-times");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        // without a catalog it browses one
        Assert.True(await client.RefreshTagsIfProgramChangedAsync());
        // an unanswered EXPLORE of a type-info object's time counts as
        // a change once for each of DB6 and DB41; then they are checked by the block list only
        Assert.True(await client.RefreshTagsIfProgramChangedAsync());
        Assert.True(await client.RefreshTagsIfProgramChangedAsync());
        Assert.False(await client.RefreshTagsIfProgramChangedAsync());
        Assert.False(await client.RefreshTagsIfProgramChangedAsync());
        emulator.Command("add-db 9 16"); // the data-block list changes, as after a download
        Assert.True(await client.RefreshTagsIfProgramChangedAsync());
        Assert.False(await client.RefreshTagsIfProgramChangedAsync());
        Assert.Equal(new byte[2], await client.ReadTagAsync("DB6.count"));
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutoRefreshTagsChecksOnAnUnknownName(bool autoRefreshTags) {
        using Emulator emulator = new Emulator("--browse", "--no-type-times");
        await using S7CommPlusClient client = await Emulator.ConnectAsync(emulator.Options(autoRefreshTags: autoRefreshTags));
        while (await client.RefreshTagsIfProgramChangedAsync()) {
            // settle the type-info objects the emulator does not answer
        }
        emulator.Command("add-db 9 16");
        // the name is unknown before and after the check
        S7CommPlusUnknownTagException e = await Assert.ThrowsAsync<S7CommPlusUnknownTagException>(() => client.ReadTagsAsync(["DB6.nope"]));
        Assert.Equal("DB6.nope", e.TagName);
        Assert.Equal(!autoRefreshTags, await client.RefreshTagsIfProgramChangedAsync());
        Assert.Empty(await client.ReadTagsAsync([]));
        Assert.Equal(new byte[2], (await client.ReadTagsAsync(["DB6.count"]))[0]);
    }

    [SkippableFact]
    public async Task BatchesAreSplitByRequestSize() {
        using Emulator emulator = new Emulator("--browse");
        await using (S7CommPlusClient client = await Emulator.ConnectAsync(emulator.Options(maxRequestBytes: 150, maxItemsPerRequest: 0))) {
            IReadOnlyList<byte[]?> values = await client.ReadDbAsync(Enumerable.Range(0, 40).Select(i => new DbRange(3, i * 6, 6)).ToList());
            for (int i = 0; i < 40; i++) {
                TestAssert.Equal(Range(i * 6, i * 6 + 6), values[i]!, "range " + i);
            }
            await client.WriteDbAsync(Enumerable.Range(0, 20).Select(i => new DbWrite(3, i * 10, [(byte) i, (byte) (i + 1)])).ToList());
            Assert.Equal(new byte[] {19, 20}, await client.ReadDbAsync(3, 190, 2));
            await Assert.ThrowsAnyAsync<ArgumentException>(() => client.WriteDbAsync(3, 0, new byte[200]));
        }
        await using (S7CommPlusClient client = await Emulator.ConnectAsync(emulator.Options(maxRequestBytes: 200))) {
            List<SubscriptionItem> items = new();
            foreach (string name in new[] {"DB6.count", "DB6.total", "DB6.count", "DB6.total"}) {
                items.Add(SubscriptionItem.FromTag(await client.GetTagAsync(name)));
            }
            await Assert.ThrowsAnyAsync<ArgumentException>(() => client.SubscribeAsync(items));
            IReadOnlyList<uint> ids = await client.SubscribeManyAsync(items);
            Assert.True(ids.Count > 1, string.Join(",", ids));
            foreach (uint id in ids) {
                Assert.Equal(id, (await client.ReceiveNotificationAsync(id, TimeSpan.FromSeconds(5))).SubscriptionId);
            }
        }
    }

    /// <summary>The refused items of a batch are named, and the others are written.</summary>
    [SkippableFact]
    public async Task ARefusedWriteNamesItsItems() {
        using Emulator emulator = new Emulator("--browse");
        await using S7CommPlusClient client = await Emulator.ConnectAsync(emulator.Options(maxItemsPerRequest: 1));
        S7CommPlusWriteException e = await Assert.ThrowsAsync<S7CommPlusWriteException>(() => client.WriteDbAsync([
            new DbWrite(7, 0, [1]), new DbWrite(99, 0, [2]), new DbWrite(7, 1, [3])]));
        S7CommPlusItemError error = Assert.Single(e.Errors);
        Assert.Equal(1, error.Index);
        Assert.NotEqual(0UL, error.ReturnValue);
        Assert.Equal(new byte[] {1, 3}, await client.ReadDbAsync(7, 0, 2));
    }

    [SkippableFact]
    public async Task AutoReconnectRunsAReadOnceMoreOnAFreshSession() {
        using Emulator emulator = new Emulator("--rst-after-read");
        await using S7CommPlusClient client = await Emulator.ConnectAsync(emulator.Options(autoReconnect: true));
        byte[] expected = {0, 1, 2, 3};
        // the emulator closes the connection after answering each read
        for (int i = 0; i < 3; i++) {
            Assert.Equal(expected, await client.ReadDbAsync(1, 0, 4));
            Assert.Equal(i, client.ConnectionGeneration);
        }
        // a write is never replayed
        await Assert.ThrowsAnyAsync<S7CommPlusConnectionLostException>(() => client.WriteDbAsync(7, 0, new byte[] {1}));
        Assert.Equal(2, client.ConnectionGeneration);
        Assert.Equal(expected, await client.ReadDbAsync(1, 0, 4));
        Assert.Equal(3, client.ConnectionGeneration);
    }

    [SkippableFact]
    public async Task ALostConnectionIsRaisedWithoutAutoReconnect() {
        using (Emulator emulator = new Emulator("--rst-after-read")) {
            await using S7CommPlusClient client = await emulator.ConnectAsync();
            Assert.Equal(new byte[] {0, 1, 2, 3}, await client.ReadDbAsync(1, 0, 4));
            await Assert.ThrowsAnyAsync<S7CommPlusConnectionLostException>(() => client.ReadDbAsync(1, 0, 4));
            await Assert.ThrowsAnyAsync<S7CommPlusConnectionLostException>(() => client.ReadDbAsync(1, 0, 4));
            await client.ReconnectAsync();
            Assert.Equal(1, client.ConnectionGeneration);
            Assert.Equal(new byte[] {0, 1, 2, 3}, await client.ReadDbAsync(1, 0, 4));
        }
        await using S7CommPlusClient unconnected = new("127.0.0.1");
        await Assert.ThrowsAsync<InvalidOperationException>(() => unconnected.ReconnectAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => unconnected.ReadDbAsync(1, 0, 4));
    }

    [SkippableFact]
    public async Task AutoReconnectMinIntervalHoldsBackASecondReconnect() {
        using Emulator emulator = new Emulator("--rst-after-read");
        await using S7CommPlusClient client = await Emulator.ConnectAsync(emulator.Options(autoReconnect: true,
            autoReconnectMinInterval: TimeSpan.FromHours(1)));
        await client.ReadDbAsync(1, 0, 4);
        await client.ReadDbAsync(1, 0, 4); // reconnects
        Assert.Equal(1, client.ConnectionGeneration);
        await Assert.ThrowsAnyAsync<S7CommPlusConnectionLostException>(() => client.ReadDbAsync(1, 0, 4));
        Assert.Equal(1, client.ConnectionGeneration);
    }

    [SkippableFact]
    public async Task ReconnectAndResubscribe() {
        using Emulator emulator = new Emulator("--browse");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        uint id = await client.SubscribeAsync([SubscriptionItem.FromTag(await client.GetTagAsync("DB6.count"))], FewCredits);
        await client.ReceiveNotificationAsync(id, TimeSpan.FromMilliseconds(5000));
        await client.WriteTagAsync("DB6.count", new byte[] {0, 5});
        await client.ReceiveNotificationAsync(id, TimeSpan.FromMilliseconds(5000));

        await client.ReconnectAsync();
        Assert.Equal(1, client.ConnectionGeneration);
        Assert.Equal(new[] {id}, client.LostSubscriptions.Select(spec => spec.SubscriptionId));
        Assert.Equal(FewCredits, client.LostSubscriptions[0].Options);

        ResubscribeResult result = await client.ResubscribeAsync();
        Assert.Empty(result.Failed);
        uint restored = result.Restored[id];
        Assert.Empty(client.LostSubscriptions);
        Assert.Equal(new byte[] {0, 5}, (await client.ReceiveNotificationAsync(restored, TimeSpan.FromMilliseconds(5000))).Values[1]);
        await client.WriteTagAsync("DB6.count", new byte[] {0, 6});
        Assert.Equal(new byte[] {0, 6}, (await client.ReceiveNotificationAsync(restored, TimeSpan.FromMilliseconds(5000))).Values[1]);
        Assert.Empty((await client.ResubscribeAsync()).Restored);

        await client.ReconnectAsync();
        client.ForgetLostSubscriptions();
        Assert.Empty(client.LostSubscriptions);
    }

    [SkippableFact]
    public async Task AlarmsAgainstAnEmulatorWithoutAlarms() {
        // The emulator has no alarms and refuses alarm subscriptions (s7commplus server.py).
        using Emulator emulator = new Emulator("--browse");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        Assert.Empty(await client.GetAlarmsAsync());
        S7CommPlusException e = await Assert.ThrowsAnyAsync<S7CommPlusException>(() => client.SubscribeAlarmsAsync());
        Assert.Contains("refused the subscription", e.Message);
        await Assert.ThrowsAnyAsync<ArgumentException>(() => client.UnsubscribeAlarmsAsync(1));
        // The session goes on, data subscriptions included.
        uint id = await client.SubscribeAsync(["DB6.count"]);
        Assert.Equal(new byte[2], (await client.ReceiveNotificationAsync(id, TimeSpan.FromMilliseconds(5000))).Values[1]);
    }

    private static async Task CpuControl(S7CommPlusClient client) {
        Assert.Equal(CpuState.Run, await client.GetCpuStateAsync());
        // The identification integration/emulator.py's s7commplus emulator reports.
        Assert.Equal(new CpuIdentification("6ES7 215-1AG40-0XB0", "S C-EMULATOR0001", 5, "V4.2.0", "Plant", "Location",
            "2026-01-01 00:00", "Emulator", "PLC_1"), await client.GetIdentificationAsync());
        DateTimeOffset time = DateTimeOffset.Parse("2026-01-02T03:04:05.1234567Z", System.Globalization.CultureInfo.InvariantCulture);
        await client.SetClockAsync(time);
        Assert.Equal(time, await client.GetClockAsync());
        await client.StopCpuAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(CpuState.Stop, await client.GetCpuStateAsync());
        await client.StartCpuAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(CpuState.Run, await client.GetCpuStateAsync());
    }

    [SkippableFact]
    public async Task CpuStateIdentificationAndClock() {
        using Emulator emulator = new Emulator();
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        await CpuControl(client);
    }

    [SkippableFact]
    public async Task CpuStateIdentificationAndClockOnSessionKeyAndTls() {
        using (Emulator emulator = new Emulator("--sessionkey", "00:0448ACCBD5A0BFD2")) {
            await using S7CommPlusClient client = await emulator.ConnectAsync();
            await CpuControl(client);
        }
        using (Emulator emulator = new Emulator("--version", "2", "--tls")) {
            await using S7CommPlusClient client = await emulator.ConnectAsync();
            await CpuControl(client);
        }
    }

    [SkippableFact]
    public async Task SessionKeyS71200() {
        using Emulator emulator = new Emulator("--sessionkey", "01:BD426B091F08731A");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        Assert.True(client.InnerConnection.SessionKeyActive);
        Assert.Equal("01:BD426B091F08731A", client.InnerConnection.SessionKeyFingerprint);
        await ReadAndWrite(client);
        Assert.True((await client.GetDataBlocksAsync()).Count >= 3);
    }

    [SkippableFact]
    public async Task SessionKeyS71500WithFragments() {
        using Emulator emulator = new Emulator("--sessionkey", "00:0448ACCBD5A0BFD2", "--max-pdu", "64");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        Assert.True(client.InnerConnection.SessionKeyActive);
        Assert.Equal(256, (await client.ReadDbAsync(3, 0, 256)).Length);
        await ReadAndWrite(client);
        Assert.True((await client.GetDataBlocksAsync()).Count >= 3);
    }

    [SkippableFact]
    public async Task SessionKeyRenewal() {
        using Emulator emulator = new Emulator("--sessionkey", "01:BD426B091F08731A");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        await client.InnerConnection.RenewSessionKeyAsync(default);
        await ReadAndWrite(client);
        await client.InnerConnection.RenewSessionKeyAsync(default);
        await ReadAndWrite(client);
    }

    [SkippableFact]
    public async Task SessionKeyLegitimation() {
        using Emulator emulator = new Emulator("--sessionkey", "01:BD426B091F08731A");
        await using S7CommPlusClient client = await emulator.ConnectAsync("secret");
        Assert.True(client.InnerConnection.SessionKeyActive);
        await ReadAndWrite(client);
    }

    [SkippableFact]
    public async Task UnadvertisedS71500KeyIsProbed() {
        using Emulator emulator = new Emulator("--sessionkey", "00:181B7B0847D11694", "--advertise", "none", "--device",
            "1;6ES7 512-1SK01-0AB0 ;V1.8");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        Assert.True(client.InnerConnection.SessionKeyActive);
        Assert.Equal("00:181B7B0847D11694", client.InnerConnection.SessionKeyFingerprint);
        await ReadAndWrite(client);
    }

    /// <summary>A CPU 1215C on FW V4.0 advertises no key and verifies frames with the key inside the blob.</summary>
    [SkippableFact]
    public async Task UnadvertisedS71200KeyIsProbedAndTheBlobKeySigns() {
        using Emulator emulator = new Emulator("--sessionkey", "01:BD426B091F08731A", "--advertise", "none", "--blob-key-signs",
            "--device", "1;6ES7 215-1HG40-0XB0 ;V4.0");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        Assert.Equal("01:BD426B091F08731A", client.InnerConnection.SessionKeyFingerprint);
        await ReadAndWrite(client);
    }

    /// <summary>
    /// A CPU 1214C on FW V4.7 reports SystemOMS 897 and takes a password only after a session setup that
    /// echoed 704; without a password its own value is echoed.
    /// </summary>
    [SkippableFact]
    public async Task APasswordLowersTheEchoedSystemOms() {
        using Emulator emulator = new Emulator("--sessionkey", "01:BD426B091F08731A", "--high-oms", "--device",
            "1;6ES7 214-1AG40-0XB0 ;V4.7");
        foreach (string? password in new[] {"secret", null}) {
            await using S7CommPlusClient client = await emulator.ConnectAsync(password);
            await ReadAndWrite(client);
        }
    }

    /// <summary>A CPU 1512SP F-1 PN FW V1.8.4 closes the connection on the first family-00 key and accepts the second.</summary>
    [SkippableFact]
    public async Task ProbeReconnectsAfterAResetAndTriesTheNextKey() {
        using Emulator emulator = new Emulator("--sessionkey", "00:181B7B0847D11694", "--advertise", "none", "--reset-wrong-key",
            "--device", "1;6ES7 512-1SK01-0AB0 ;V1.8");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        Assert.Equal("00:181B7B0847D11694", client.InnerConnection.SessionKeyFingerprint);
        Assert.Equal(Protocol.V2, client.InnerConnection.QualifierVersion);
        await ReadAndWrite(client);
    }

    /// <summary>The emulator arguments of a plain, a SessionKey and a TLS session.</summary>
    public static readonly TheoryData<string> SessionKinds = new() {
        "", "--sessionkey 00:0448ACCBD5A0BFD2", "--version 2 --tls",
    };

    private static Emulator Browsing(string kind) =>
        new((kind + " --browse").Split(' ', StringSplitOptions.RemoveEmptyEntries));

    [SkippableTheory]
    [MemberData(nameof(SessionKinds))]
    public async Task AnIdleNotificationWaitKeepsTheSession(string kind) {
        using Emulator emulator = Browsing(kind);
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        uint id = await client.SubscribeAsync([SubscriptionItem.FromTag(await client.GetTagAsync("DB6.count"))], FewCredits);
        await client.ReceiveNotificationAsync(id, TimeSpan.FromMilliseconds(5000));
        for (byte i = 1; i <= 2; i++) {
            await Assert.ThrowsAsync<S7CommPlusTimeoutException>(() => client.ReceiveNotificationAsync(id, TimeSpan.FromMilliseconds(200)));
            Assert.True(client.IsConnected);
            await client.WriteTagAsync("DB6.count", new byte[] {0, i});
            Assert.Equal(new byte[] {0, i}, (await client.ReceiveNotificationAsync(id, TimeSpan.FromMilliseconds(5000))).Values[1]);
        }
    }

    [SkippableTheory]
    [MemberData(nameof(SessionKinds))]
    public async Task RequestsRunDuringANotificationWait(string kind) {
        using Emulator emulator = Browsing(kind);
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        uint id = await client.SubscribeAsync([SubscriptionItem.FromTag(await client.GetTagAsync("DB6.count"))], FewCredits);
        await client.ReceiveNotificationAsync(id, TimeSpan.FromSeconds(5));
        Task<SubscriptionNotification> waiting = client.ReceiveNotificationAsync(id, TimeSpan.FromSeconds(20));
        Stopwatch clock = Stopwatch.StartNew();
        for (int i = 0; i < 20; i++) {
            Assert.Equal(Range(2, 6), await client.ReadDbAsync(1, 2, 4));
        }
        Assert.False(waiting.IsCompleted);
        await client.WriteTagAsync("DB6.count", [0, 9]);
        Assert.Equal(new byte[] {0, 9}, (await waiting.WaitAsync(TimeSpan.FromSeconds(10))).Values[1]);
        Assert.True(clock.ElapsedMilliseconds < 15_000);

        waiting = client.ReceiveNotificationAsync(id, Timeout.InfiniteTimeSpan);
        await Task.Delay(100);
        Assert.False(waiting.IsCompleted);
        await client.CloseAsync();
        await Assert.ThrowsAsync<S7CommPlusConnectionLostException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [SkippableTheory]
    [MemberData(nameof(SessionKinds))]
    public async Task CancelingANotificationWaitKeepsTheSession(string kind) {
        using Emulator emulator = Browsing(kind);
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        uint id = await client.SubscribeAsync(["DB6.count"], FewCredits);
        await client.ReceiveNotificationAsync(id, TimeSpan.FromSeconds(5));
        using CancellationTokenSource stop = new();
        Task<SubscriptionNotification> waiting = client.ReceiveNotificationAsync(id, Timeout.InfiniteTimeSpan, stop.Token);
        await Task.Delay(100);
        Assert.False(waiting.IsCompleted);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(client.IsConnected);
        await client.WriteTagAsync("DB6.count", [0, 7]);
        Assert.Equal(new byte[] {0, 7}, (await client.ReceiveNotificationAsync(id, TimeSpan.FromSeconds(5))).Values[1]);
    }

    [SkippableFact]
    public async Task NotificationsComeAsAStream() {
        using Emulator emulator = Browsing("");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        uint id = await client.SubscribeAsync(["DB6.count"], FewCredits);
        using CancellationTokenSource stop = new();
        byte seen = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => {
            await foreach (SubscriptionNotification n in client.ReadNotificationsAsync(id, stop.Token)) {
                Assert.Equal(new byte[] {0, seen}, n.Values[1]);
                if (seen == 5) {
                    stop.CancelAfter(200);
                } else {
                    await client.WriteTagAsync("DB6.count", [0, ++seen]);
                }
            }
        }).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(5, seen);
        Assert.Equal(new SubscriptionDiagnostics(id, 0, 0, 0), client.GetSubscriptionDiagnostics(id));
        await client.ReconnectAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => client.ReceiveNotificationAsync(id, TimeSpan.Zero));
    }

    /// <summary>Tasks that each wait for a subscription of their own, while others read and write.</summary>
    [SkippableFact]
    public async Task ManyTasksShareTheSession() {
        using Emulator emulator = Browsing("");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        async Task FollowAsync(string tag, int size) {
            uint id = await client.SubscribeAsync([tag], FewCredits);
            await client.ReceiveNotificationAsync(id, TimeSpan.FromSeconds(10));
            for (byte i = 1; i <= 10; i++) {
                byte[] value = new byte[size];
                value[^1] = i;
                await client.WriteTagAsync(tag, value);
                Assert.Equal(value, (await client.ReceiveNotificationAsync(id, TimeSpan.FromSeconds(10))).Values[1]);
            }
        }
        async Task ReadAsync() {
            for (int i = 0; i < 50; i++) {
                Assert.Equal(Range(2, 6), await client.ReadDbAsync(1, 2, 4));
            }
        }
        await Task.WhenAll(FollowAsync("DB6.count", 2), FollowAsync("DB6.total", 4), ReadAsync(), ReadAsync())
            .WaitAsync(TimeSpan.FromSeconds(40));
    }

    /// <summary>Canceling a request the PLC has closes the session, as its reply would come later; one that waits its turn does not.</summary>
    [SkippableFact]
    public async Task CancelingARequest() {
        using Emulator emulator = new Emulator();
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.ReadDbAsync(1, 0, 4, new CancellationToken(true)));
        Assert.True(client.IsConnected);
        Assert.Equal(Range(0, 4), await client.ReadDbAsync(1, 0, 4));
        await client.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => client.ReadDbAsync(1, 0, 4));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => client.ConnectAsync());
    }

    [SkippableFact]
    public async Task AnyQueuedNotificationIsReturnedWithoutAnId() {
        using Emulator emulator = Browsing("");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        uint first = await client.SubscribeAsync(["DB6.count"]);
        uint second = await client.SubscribeAsync(["DB6.total"]);
        // waiting for the second queues what comes for the first
        await client.ReceiveNotificationAsync(second, TimeSpan.FromMilliseconds(5000));
        Assert.Equal(first, (await client.ReceiveNotificationAsync(null, TimeSpan.FromMilliseconds(5000))).SubscriptionId);
    }

    [SkippableFact]
    public async Task ASystemEventDuringANotificationWaitIsSkipped() {
        using Emulator emulator = Browsing("");
        using Relay relay = new Relay(emulator.port);
        await using S7CommPlusClient client = await Emulator.ConnectAsync(emulator.Options(port: relay.Port));
        relay.Inject(ByteWriter.Concat(new byte[] {0x72, 0xfe, 0, 16}, new byte[16]));
        await Assert.ThrowsAsync<S7CommPlusTimeoutException>(() => client.ReceiveNotificationAsync(null, TimeSpan.FromMilliseconds(300)));
        Assert.Equal(Range(2, 6), await client.ReadDbAsync(1, 2, 4));
    }

    [SkippableTheory]
    [InlineData("")]
    [InlineData("--version 2 --tls")]
    public async Task AStreamOutOfStepClosesTheSession(string kind) {
        using Emulator emulator = Browsing(kind);
        using Relay relay = new Relay(emulator.port);
        await using S7CommPlusClient client = await Emulator.ConnectAsync(emulator.Options(port: relay.Port));
        // no S7CommPlus frame header; no TLS record either
        relay.InjectBeforeReply(new byte[] {0x55, 0x55, 0x55, 0x55, 0x55, 0x55, 0x55, 0x55});
        await Assert.ThrowsAnyAsync<S7CommPlusException>(() => client.ReadDbAsync(1, 2, 4));
        Assert.False(client.IsConnected);
        await client.ReconnectAsync();
        Assert.Equal(Range(2, 6), await client.ReadDbAsync(1, 2, 4));
    }

    [SkippableFact]
    public async Task DatablockNumbersOutOfRangeAreRefused() {
        using Emulator emulator = new Emulator();
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        foreach (int db in new[] {-1, 0, 65536, 65536 + 7}) {
            await Assert.ThrowsAsync<ArgumentException>(() => client.WriteDbAsync(db, 0, new byte[] {1}));
            await Assert.ThrowsAsync<ArgumentException>(() => client.ReadDbAsync(db, 0, 1));
        }
        Assert.Equal(new byte[4], await client.ReadDbAsync(7, 0, 4));
    }

    [SkippableFact]
    public async Task ReconnectSendsThePasswordOfTheOptions() {
        using Emulator emulator = new Emulator("--sessionkey", "01:BD426B091F08731A");
        using Relay relay = new Relay(emulator.port);
        await using (S7CommPlusClient client = await Emulator.ConnectAsync(emulator.Options("secret", port: relay.Port))) {
            await client.ReconnectAsync();
        }
        await using S7CommPlusClient other = await Emulator.ConnectAsync(emulator.Options(port: relay.Port));
        List<long> sent = relay.Sent();
        long without = sent[2];
        // the first connection also carried the DeleteObject that ended it
        Assert.True(sent[1] > without + 100, "reconnect sent " + sent[1] + " bytes, a connect without password " + without);
    }

    [SkippableFact]
    public async Task ReconnectUsesTheCredentialsThePlcAccepted() {
        using Emulator emulator = new Emulator("--version", "2", "--tls", "--device", NEW_DEVICE, "--protection-level", "4",
            "--password", "secret");
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        await Assert.ThrowsAsync<S7CommPlusAuthenticationException>(() => client.AuthenticateAsync("wrong", ""));
        await client.ReconnectAsync();
        Assert.Equal(ProtectionLevel.NoAccess, client.ProtectionLevel);
        await client.AuthenticateAsync("secret", "");
        await client.ReconnectAsync();
        Assert.Equal(ProtectionLevel.None, client.ProtectionLevel);
    }

    [SkippableFact]
    public async Task ARefusedPasswordLeavesNoSessionOpen() {
        using Emulator emulator = new Emulator("--version", "2", "--tls", "--device", NEW_DEVICE, "--protection-level", "4",
            "--password", "secret");
        await using S7CommPlusClient client = new("127.0.0.1", emulator.Options("wrong"));
        await Assert.ThrowsAsync<S7CommPlusAuthenticationException>(() => client.ConnectAsync());
        Assert.False(client.IsConnected);
        await Assert.ThrowsAsync<S7CommPlusAuthenticationException>(() => client.ReconnectAsync());
        Assert.False(client.IsConnected);
    }

    [SkippableFact]
    public async Task TlsWithACaChecksTheHostName() {
        using Emulator emulator = new Emulator("--version", "2", "--tls");
        // the emulator's certificate names 127.0.0.1 only
        await using S7CommPlusClient refused = new("localhost", emulator.Options());
        S7CommPlusException e = await Assert.ThrowsAnyAsync<S7CommPlusException>(() => refused.ConnectAsync());
        Assert.Contains("not for localhost", e.Message);
        await using S7CommPlusClient client = await emulator.ConnectAsync();
        TlsOptions pin = new() {CertificateFingerprint = client.CertificateFingerprint};
        await using S7CommPlusClient pinned = new("localhost", emulator.Options(tls: pin));
        await pinned.ConnectAsync();
        Assert.True(pinned.IsConnected);
    }

    [SkippableFact]
    public async Task TlsNeedsACheckOfTheCertificate() {
        using Emulator emulator = new Emulator("--version", "2", "--tls");
        ArgumentException e = Assert.Throws<ArgumentException>(
            () => new S7CommPlusClient("127.0.0.1", emulator.Options(tls: new TlsOptions())));
        Assert.Contains("AllowUntrustedCertificate", e.Message);
        await using S7CommPlusClient client = await Emulator.ConnectAsync(
            emulator.Options(tls: new TlsOptions {AllowUntrustedCertificate = true}));
        Assert.True(client.IsTlsActive);
    }
}
