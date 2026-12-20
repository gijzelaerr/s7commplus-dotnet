using System.Text;
using Xunit;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;



public class VlqTest {
    private static byte[] Bytes(params int[] values) {
        byte[] data = new byte[values.Length];
        for (int i = 0; i < values.Length; i++) {
            data[i] = (byte) values[i];
        }
        return data;
    }

    [Fact]
    public void KnownValues() {
        Assert.Equal(new Vlq.Decoded(128, 2), Vlq.DecodeUInt32(Bytes(0x81, 0x00), 0));
        Assert.Equal(new Vlq.Decoded(-64, 1), Vlq.DecodeInt32(Bytes(0x40), 0));
        byte[] nine = new byte[9];
        Array.Fill(nine, (byte) 0xff);
        Assert.Equal(new Vlq.Decoded(-1, 9), Vlq.DecodeUInt64(nine, 0));
        Assert.Equal("18446744073709551615", J.ToUnsignedString(Vlq.DecodeUInt64(nine, 0).Value));
        Assert.Equal(new Vlq.Decoded(-1, 9), Vlq.DecodeInt64(nine, 0));
    }

    [Fact]
    public void Rejections() {
        DecodeException tooLong = Assert.ThrowsAny<DecodeException>(() => Vlq.DecodeUInt32(Bytes(0x80, 0x80, 0x80, 0x80, 0x80, 0x00), 0));
        Assert.Equal(DecodeError.TooLong, tooLong.Reason);
        DecodeException truncated = Assert.ThrowsAny<DecodeException>(() => Vlq.DecodeUInt32(Bytes(0x81), 0));
        Assert.Equal(DecodeError.Truncated, truncated.Reason);
    }

    [Fact]
    public void OracleLines() {
        Assert.Equal("ok 5 2", DecodeOracle.Answer("u32 8005"));
        Assert.Equal("err", DecodeOracle.Answer("u32"));
        Assert.Equal("err", DecodeOracle.Answer("pvalue 00"));
    }
}
