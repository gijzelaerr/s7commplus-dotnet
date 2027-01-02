#nullable enable

using System.Net;
using System.Text;

namespace S7CommPlus;

/// <summary>The settings of a PLC's PROFINET interface X1.</summary>
/// <param name="Address">The IPv4 address.</param>
/// <param name="SubnetMask">The subnet mask.</param>
/// <param name="Router">The default gateway, <c>0.0.0.0</c> when none is set.</param>
/// <param name="DeviceName">The PROFINET device name, or null when the PLC did not send one.</param>
public sealed record NetworkParameters(IPAddress Address, IPAddress SubnetMask, IPAddress Router, string? DeviceName) {
    // Layouts as s7commplus's network module and s7commplus-lean Network.lean read them (gijzelaerr/s7commplus-python#298),
    // from replies of a CPU 1211C FW V4.7, a CPU 1512SP F-1 PN FW V1.8.4, a CPU 1511-1 PN FW V2.9.9 and a CPU 1512SP F-1 PN
    // FW V4.1.6.

    /// <summary>The CPU object, whose name is the station name.</summary>
    internal const long STATION_RID = 0x30;
    internal const long STATION_NAME = 233;
    internal const long RID = 0x4D;

    /// <summary>The interface's records, a sparse array of BLOBs.</summary>
    internal const long RECORDS = 3586;
    private const long IP_RECORD = 4097;
    private const long NAME_RECORD = 4100;

    /// <summary>The station name, or null when the CPU object does not carry it.</summary>
    internal static string? StationName(List<Explored> roots) {
        return Explored.Find(roots, STATION_RID).Attributes.GetValueOrDefault(STATION_NAME) is Value name
                ? Replies.BlockName(name.RawBytes()) : null;
    }

    internal static NetworkParameters Parse(List<Explored> roots) {
        if (Explored.Find(roots, RID).Attributes.GetValueOrDefault(RECORDS) is not Value.Sparse {Datatype: DataType.BLOB} records) {
            throw new S7CommPlusException("EXPLORE reply does not carry the network parameters");
        }
        byte[]? RecordOf(long key) => records.Entries.Where(entry => entry.Key == key).Select(entry => entry.Value.Data).FirstOrDefault();
        if (RecordOf(IP_RECORD) is not {Length: 20} ip || !ip.AsSpan(0, 8).SequenceEqual(new byte[] {0x30, 0, 0, 16, 1, 0, 0, 0})) {
            throw new S7CommPlusException("Network parameters without a well-formed IP record");
        }
        IPAddress At(int offset) => new(ip.AsSpan(offset, 4));
        return new NetworkParameters(At(8), At(12), At(16), RecordOf(NAME_RECORD) is {} name ? DeviceNameOf(name) : null);
    }

    /// <summary>Type 0xA201, the length, 01 00 00 00, the name's length, two bytes sent as zero, the ASCII name and zeros.</summary>
    private static string DeviceNameOf(byte[] record) {
        try {
            ByteReader input = new(record);
            bool wellFormed = input.U16() == 0xA201 && input.U16() == record.Length - 4 && input.U32() == 0x01000000;
            int size = input.U16();
            input.U16();
            byte[] name = input.Bytes(size);
            if (wellFormed && name.All(b => b < 0x80) && input.Rest().All(b => b == 0)) {
                return Encoding.ASCII.GetString(name);
            }
        } catch (DecodeException e) {
            throw new S7CommPlusException("Network parameters with a malformed name record", e);
        }
        throw new S7CommPlusException("Network parameters with a malformed name record");
    }
}
