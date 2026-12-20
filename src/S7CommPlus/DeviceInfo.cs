using System.Text;
using System.Text.RegularExpressions;

namespace S7CommPlus;


/// <summary>What a PLC's ServerSessionVersion says about it, ported from s7commplus <c>devices.py</c>.</summary>
public sealed record DeviceInfo(string DeviceString, string OrderNumber, string Firmware, string? Name, string? Family) {
    /// <summary>
    /// Order number to module name for S7-1200/1500 controllers, their SIPLUS variants, the
    /// software controllers and PLCSIM, from s7commplus (resource <c>devices.tsv</c>).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> DEVICE_NAMES = LoadNames();

    private static readonly Regex SP_OR_SOFTWARE = new("\\b1\\d{3}SP|\\b15\\d\\dS\\b");

    private static Dictionary<string, string> LoadNames() {
        Dictionary<string, string> names = new();
        using Stream input = typeof(DeviceInfo).Assembly.GetManifestResourceStream("S7CommPlus.devices.tsv")
            ?? throw new InvalidOperationException("devices.tsv is missing");
        using var reader = new StreamReader(input, Encoding.UTF8);
        foreach (string line in reader.ReadToEnd().JSplit("\r?\n")) {
            if (line.IsEmpty() || line.JStartsWith("#")) {
                continue;
            }
            int tab = line.JIndexOf('\t');
            names.Put(line.JSubstring(0, tab), line.JSubstring(tab + 1));
        }
        return names;
    }

    /// <summary>
    /// Splits a PAOM string <c>&lt;series&gt;;&lt;order number&gt;;&lt;firmware&gt;</c>, with any padding around the
    /// fields, or returns null when it has fewer than three fields.
    /// </summary>
    public static DeviceInfo? Parse(string DeviceString) {
        string[] fields = DeviceString.JSplit(";", -1);
        if (fields.Length < 3 || fields[1].PyStrip().IsEmpty()) {
            return null;
        }
        string OrderNumber = fields[1].PyStrip();
        return new DeviceInfo(DeviceString, OrderNumber, fields[fields.Length - 1].PyStrip(), NameOf(OrderNumber),
                FamilyOf(OrderNumber));
    }

    /// <summary>The module name of an order number (or of the middle field of a PAOM string), or null.</summary>
    public static string? NameOf(string OrderNumber) {
        string key = OrderNumber.PyStrip();
        if (key.Contains(";")) {
            string[] fields = key.JSplit(";", -1);
            key = fields[1].PyStrip();
        }
        return DEVICE_NAMES.Get(key);
    }

    /// <summary>
    /// The controller family: <c>s7-1200</c>, <c>s7-1500</c>, <c>s7-1500-sp</c> (SP and
    /// software controllers), <c>plcsim</c> or <c>et200</c>; null when unknown.
    /// </summary>
    public static string? FamilyOf(string OrderNumber) {
        string? name = NameOf(OrderNumber);
        if (name == null) {
            return null;
        }
        string upper = name.ToUpperInvariant();
        if (upper.Contains("ET200")) {
            return "et200";
        }
        if (upper.Contains("SIM") || upper.Contains("SIMULATION")) {
            return "plcsim";
        }
        if (SP_OR_SOFTWARE.IsMatch(upper)) {
            return "s7-1500-sp";
        }
        if (upper.Contains("CPU 15")) {
            return "s7-1500";
        }
        if (upper.Contains("CPU 12")) {
            return "s7-1200";
        }
        return null;
    }
}
