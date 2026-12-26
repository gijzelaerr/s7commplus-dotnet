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
var client = new S7CommPlusClient(args[0], SessionOptions());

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

async Task WriteAndReadAsync()
{
    written = [];
    var data = new byte[1 + random.Next(Longest)];
    random.NextBytes(data);
    start = random.Next(DbSize - data.Length);
    await client.WriteDbAsync(Db, start, data);
    written = data;
    Compare(await client.ReadDbAsync(Db, start, data.Length), data);
}

async Task ReadItemsAsync()
{
    if (written.Length < 8)
    {
        await WriteAndReadAsync();
        return;
    }
    var items = new List<DbRange>();
    for (var i = 0; i < 5; i++)
    {
        var size = 1 + random.Next(Math.Min(200, written.Length));
        items.Add(new DbRange(Db, start + random.Next(written.Length - size + 1), size));
    }
    var got = await client.ReadDbAsync(items);
    if (got.Count != items.Count)
    {
        wrongSize++;
        return;
    }
    for (var i = 0; i < items.Count; i++)
    {
        // A damaged reply can say that the PLC could not read an item: an error, not a value of the wrong size.
        var value = got[i] ?? throw new S7CommPlusException($"The PLC could not read item {i + 1}");
        Compare(value, written.AsSpan(items[i].Start - start, items[i].Length));
    }
}

async Task InformationAsync()
{
    switch (random.Next(3))
    {
        case 0:
            await client.GetCpuStateAsync();
            break;
        case 1:
            await client.GetClockAsync();
            break;
        default:
            await client.GetDataBlocksAsync();
            break;
    }
}

// The options of the session STRESS_SESSION names: plain, sessionkey or tls:SHA256.
S7CommPlusClientOptions SessionOptions()
{
    var session = (Environment.GetEnvironmentVariable("STRESS_SESSION") ?? "plain").Split(':');
    return new S7CommPlusClientOptions
    {
        Port = port,
        ConnectTimeout = TimeSpan.FromSeconds(2),
        RequestTimeout = TimeSpan.FromSeconds(0.5),
        MaxItemsPerRequest = 1, // so that one read has several requests on their way at once
        BrowseTimeout = TimeSpan.FromSeconds(0.5),
        Tls = session[0] == "tls" ? new TlsOptions { CertificateFingerprint = session[1] } : null,
        SessionKeyKey2ForTesting = session[0] == "sessionkey" ? [.. Enumerable.Range(100, 24).Select(i => (byte)i)] : null,
    };
}

var clock = Stopwatch.StartNew();
while (clock.Elapsed < length)
{
    var began = clock.ElapsedMilliseconds;
    try
    {
        if (!client.IsConnected)
        {
            connects++;
            await client.ConnectAsync();
        }
        else
        {
            var choice = random.Next(500);
            if (choice == 0)
            {
                await client.CloseAsync();
            }
            else if (choice < 250)
            {
                await WriteAndReadAsync();
            }
            else if (choice < 400)
            {
                await ReadItemsAsync();
            }
            else
            {
                await InformationAsync();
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
        if (e is not S7CommPlusException)
        {
            unexpected.Add(e.ToString());
        }
        await Task.Delay(10);
    }
    slowest = Math.Max(slowest, clock.ElapsedMilliseconds - began);
}
await client.CloseAsync();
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
