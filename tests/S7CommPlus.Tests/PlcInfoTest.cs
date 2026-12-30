using System.Text;
using Xunit;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;



/// <summary>Operating state, identification and clock requests against s7commplus vectors.</summary>
public class PlcInfoTest {
    [Fact]
    public void RequestsMatchPython() {
        Assert.Equal("00000034019077000801000004e88969001200000000896a001300896b000400000000000000",
                ByteWriter.Hex(PlcInfo.OperatingStatePayload(PlcInfo.STOP)));
        Assert.Equal("00000034019077000803000004e88969001200000000896a001300896b000400000000000000",
                ByteWriter.Hex(PlcInfo.OperatingStatePayload(PlcInfo.RUN)));
        Assert.Equal("0000003201927500101886caf223f1fc00000004e88969001200000000896a001300896b000400000000000000",
                ByteWriter.Hex(PlcInfo.ClockWritePayload(DateTimeOffset.Parse("2026-01-02T03:04:05.123456Z"))));
        Assert.Equal("000000322004019275000004e88969001200000000896a001300896b00040000000100000000",
                ByteWriter.Hex(PlcInfo.ClockReadPayload()));
        List<string> reads = new();
        foreach (byte[] payload in PlcInfo.IdentificationReads().Values) {
            reads.Add(ByteWriter.Hex(payload));
        }
        Assert.Equal(J.ListOf("000000312004019d29000004e88969001200000000896a001300896b00040000000100000000",
                "000000312004019f5f000004e88969001200000000896a001300896b00040000000100000000",
                "000000312004019f60000004e88969001200000000896a001300896b00040000000100000000",
                "000000312004019f61000004e88969001200000000896a001300896b00040000000100000000",
                "000000322004018169000004e88969001200000000896a001300896b00040000000100000000"), reads);
        Assert.ThrowsAny<ArgumentException>(() => PlcInfo.ClockWritePayload(DateTimeOffset.Parse("1969-12-31T23:59:59Z")));
    }

    [Fact]
    public void CpuStateFromTheFallbackAttributes() {
        // a39f00 (8064) and a39f01 (8065) as scalar UINTs.
        Assert.Equal("RUN", PlcInfo.ParseCpuState(ByteWriter.Unhex("00a3bf0000030001a3bf0100030007")));
        Assert.Equal("STOP", PlcInfo.ParseCpuState(ByteWriter.Unhex("00a3bf0000030000a3bf0100030000")));
        Assert.Equal("UNKNOWN", PlcInfo.ParseCpuState(ByteWriter.Unhex("00a3bf0000030001")));
        Assert.Equal("UNKNOWN", PlcInfo.ParseCpuState(new byte[0]));
    }

    /// <summary>The replies of a CPU 1214C (firmware V4.7.3) with no project loaded (gijzelaerr/s7commplus-python#352).</summary>
    [Fact]
    public void EmptyRecordsLeaveTheirFieldsNull() {
        Dictionary<long, byte[]> replies = new() {
            [PlcInfo.IM1_DATA] = ByteWriter.Unhex("0000001400000900000000"),
            [PlcInfo.IM2_DATA] = ByteWriter.Unhex("0000001400000b00000000"),
            [PlcInfo.IM3_DATA] = ByteWriter.Unhex("0000001400000d00000000"),
        };
        Assert.Equal(new PlcInfo.Identification(null, null, null, null, null, null, null, null, null), PlcInfo.DecodeIdentification(replies));
        Dictionary<long, byte[]> im0 = new() {[PlcInfo.IM0_DATA] = replies[PlcInfo.IM1_DATA]};
        Assert.Throws<S7CommPlusException>(() => PlcInfo.DecodeIdentification(im0));
    }
}
