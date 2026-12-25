using System.Text;
using Xunit;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;



/// <summary>The request layout of V1 SessionKey sessions (s7commplus's default V1 SessionKey profile).</summary>
public class V1SessionKeyProfileTest {
    /// <summary>
    /// A GetMultiVariables that s7commplus sent to a CPU 1512SP F-1 PN FW V1.8.4 (key family 00) on
    /// a V1 SessionKey session, which the CPU answered: a symbolic read of DB1 LID 1 with the V2
    /// ObjectQualifier layout and IntegrityId 2 before the four-byte fill. The CPU reset the
    /// connection on the V1 layout, which is two bytes longer (a fixed-width key qualifier).
    /// </summary>
    private const string PLC2_REQUEST = "310000054c00000005000003a334"
            + "0000000001050088d0b8800102937601000004e88969001200000000896a001300896b00040000020000000072030000";

    [Fact]
    public void DataRequestsUseTheV2QualifierOnAV1SessionKeySession() {
        Assert.Equal(Protocol.V2, Connection.SelectQualifierVersion(Protocol.V1, true));
        Assert.Equal(Protocol.V1, Connection.SelectQualifierVersion(Protocol.V1, false));
        Assert.Equal(Protocol.V2, Connection.SelectQualifierVersion(Protocol.V2, false));
        Assert.Equal(Protocol.V3, Connection.SelectQualifierVersion(Protocol.V3, false));
    }

    [Fact]
    public void SymbolicReadMatchesTheCapturedRequest() {
        byte[] payload = Requests.ReadPayload(J.ListOf(Requests.SymbolicAddress(Requests.DbArea(1), J.ListOf(1L), 0)),
                Connection.SelectQualifierVersion(Protocol.V1, true));
        byte[] body = ByteWriter.Concat(J.CopyOf(payload, payload.Length - 4), Vlq.EncodeUInt32(2),
                J.CopyOfRange(payload, payload.Length - 4, payload.Length));
        byte[] header = ByteWriter.Unhex("310000054c00000005000003a334");
        string frame = ByteWriter.Hex(ByteWriter.Concat(header, body, ByteWriter.Unhex("72030000")));
        Assert.Equal(PLC2_REQUEST, frame);
    }
}
