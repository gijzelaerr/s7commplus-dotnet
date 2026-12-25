using System.Text;
using System.Text.RegularExpressions;

namespace S7CommPlus;


/// <summary>What a PLC says about itself when a session opens.</summary>
/// <param name="DeviceString">The text the PLC sent.</param>
/// <param name="OrderNumber">The order number, such as <c>6ES7 512-1SK01-0AB0</c>.</param>
/// <param name="Firmware">The firmware version, such as <c>V2.9</c>.</param>
/// <param name="Name">The name of the module, or null when the order number is not known.</param>
/// <param name="Family">
/// <c>s7-1200</c>, <c>s7-1500</c>, <c>s7-1500-sp</c> (SP and software controllers), <c>plcsim</c> or <c>et200</c>; null when
/// unknown.
/// </param>
public sealed record DeviceInfo(string DeviceString, string OrderNumber, string Firmware, string? Name, string? Family) {
    /// <summary>
    /// Order number to module name for S7-1200/1500 controllers, their SIPLUS variants, the
    /// software controllers and PLCSIM, from s7commplus (resource <c>devices.tsv</c>).
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> DEVICE_NAMES = LoadNames();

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
    internal static DeviceInfo? Parse(string DeviceString) {
        string[] fields = DeviceString.JSplit(";", -1);
        if (fields.Length < 3 || fields[1].PyStrip().IsEmpty()) {
            return null;
        }
        string OrderNumber = fields[1].PyStrip();
        return new DeviceInfo(DeviceString, OrderNumber, fields[fields.Length - 1].PyStrip(), NameOf(OrderNumber),
                FamilyOf(OrderNumber));
    }

    /// <summary>The module name of an order number (or of the middle field of a PAOM string), or null.</summary>
    internal static string? NameOf(string OrderNumber) {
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
    internal static string? FamilyOf(string OrderNumber) {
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
