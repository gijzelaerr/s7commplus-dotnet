// The stress client integration/stress.py runs: HOST PORT SECONDS SEED. It writes and reads back data, reads several
// items at once and asks for CPU information until SECONDS have passed, connects again when the connection is gone, and
// prints what happened as one line of JSON.

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using S7CommPlus;

const int Db = 2;
const int DbSize = 65536;
const int Longest = 700;

if (args.Length != 4)
{
    Console.Error.WriteLine("usage: s7-stress HOST PORT SECONDS SEED");
    return 2;
}
var length = TimeSpan.FromSeconds(double.Parse(args[2], CultureInfo.InvariantCulture));
var random = new Random(int.Parse(args[3], CultureInfo.InvariantCulture));
var port = int.Parse(args[1], CultureInfo.InvariantCulture);
int ok = 0, errors = 0, connects = 0, mismatches = 0, wrongSize = 0, start = 0;
long slowest = 0;
var recovered = false;
var unexpected = new List<string>();
byte[] written = []; // what the last successful write left at start
var client = new Client();

void Compare(byte[] got, ReadOnlySpan<byte> want)
{
    if (got.Length != want.Length)
    {
        wrongSize++;
    }
    else if (!want.SequenceEqual(got))
    {
        mismatches++;
    }
}

void WriteAndRead(Client c)
{
    written = [];
    var data = new byte[1 + random.Next(Longest)];
    random.NextBytes(data);
    start = random.Next(DbSize - data.Length);
    c.DbWrite(Db, start, data);
    written = data;
    Compare(c.DbRead(Db, start, data.Length), data);
}

void ReadItems(Client c)
{
    if (written.Length < 8)
    {
        WriteAndRead(c);
        return;
    }
    var items = new List<Client.DbRange>();
    for (var i = 0; i < 5; i++)
    {
        var size = 1 + random.Next(Math.Min(200, written.Length));
        items.Add(new Client.DbRange(Db, start + random.Next(written.Length - size + 1), size));
    }
    var got = c.DbReadMulti(items);
    if (got.Count != items.Count)
    {
        wrongSize++;
        return;
    }
    for (var i = 0; i < items.Count; i++)
    {
        Compare(got[i], written.AsSpan((int)items[i].Start - start, items[i].Size));
    }
}

void Information(Client c)
{
    switch (random.Next(3))
    {
        case 0:
            c.GetCpuState();
            break;
        case 1:
            c.GetPlcTime();
            break;
        default:
            c.ListDatablocks();
            break;
    }
}

// The options of the session STRESS_SESSION names: plain, sessionkey or tls:SHA256.
Connection.Options SessionOptions()
{
    var options = new Connection.Options().Timeout(2000).RequestTimeout(500).ExploreTimeout(500);
    var session = (Environment.GetEnvironmentVariable("STRESS_SESSION") ?? "plain").Split(':');
    return session[0] switch
    {
        "tls" => options.Tls(new TlsOptions().PinnedFingerprint(session[1])),
        "sessionkey" => options.SessionKeyKey2ForTesting([.. Enumerable.Range(100, 24).Select(i => (byte)i)]),
        _ => options,
    };
}

var clock = Stopwatch.StartNew();
while (clock.Elapsed < length)
{
    var began = clock.ElapsedMilliseconds;
    try
    {
        if (!client.Connected())
        {
            connects++;
            client.Connect(args[0], port, SessionOptions());
        }
        else
        {
            var choice = random.Next(500);
            if (choice == 0)
            {
                client.Close();
            }
            else if (choice < 250)
            {
                WriteAndRead(client);
            }
            else if (choice < 400)
            {
                ReadItems(client);
            }
            else
            {
                Information(client);
            }
        }
        ok++;
        recovered = true;
    }
    catch (Exception e)
    {
        errors++;
        recovered = false;
        Console.Error.WriteLine($"{e.GetType().Name}: {e.Message}");
        if (e is not IOException)
        {
            unexpected.Add(e.ToString());
        }
        Thread.Sleep(10);
    }
    slowest = Math.Max(slowest, clock.ElapsedMilliseconds - began);
}
client.Close();
Console.WriteLine(JsonSerializer.Serialize(new Dictionary<string, object>
{
    ["ok"] = ok,
    ["errors"] = errors,
    ["connects"] = connects,
    ["mismatches"] = mismatches,
    ["wrong_size"] = wrongSize,
    ["unexpected"] = unexpected,
    ["slowest_ms"] = slowest,
    ["recovered"] = recovered,
}));
return 0;
