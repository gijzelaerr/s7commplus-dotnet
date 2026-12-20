using System.Text;
using Xunit;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;



/// <summary>ServerSessionVersion OMS versions and device strings, with what s7commplus gives for the same input.</summary>
public class SessionInfoTest {
    private static long[] Oms(string hex) {
        return Legitimation.SessionOmsVersion(TestSupport.Unhex(hex));
    }

    [Fact]
    public void OmsVersionMatchesPython() {
        // s7commplus legitimation.extract_session_oms_version on the same bytes
        Assert.Equal(new long[] {192, 0}, Oms("001700000000823b00048140823f00151a313b36455337203531322d31534b30312d"
                + "304142303b56312e38823c00040000"));
        Assert.Equal(new long[] {448}, Oms("001700000000823f00151a313b36455337203531322d31534b30312d304142303b"
                + "56312e38823b0004834000"));
        Assert.Null(Oms("001700000000823d000201823b00044000")); // stops at an element it cannot size
        Assert.Null(Oms("000405")); // a bare UDInt
        Assert.Equal(new long[] {192}, Oms("001700000000823b00048140823c00"));
        Assert.Null(Legitimation.SessionOmsVersion(null));
    }

    [Fact]
    public void DeviceStrings() {
        Assert.Equal(new DeviceInfo("1;6ES7 215-1AG40-0XB0 ;V4.2", "6ES7 215-1AG40-0XB0", "V4.2", "CPU 1215C DC/DC/DC",
                "s7-1200"), DeviceInfo.Parse("1;6ES7 215-1AG40-0XB0 ;V4.2"));
        Assert.Equal("s7-1500-sp", DeviceInfo.Parse("1;6ES7 512-1SM03-0AB0;V4.1").Family);
        Assert.Equal("plcsim", DeviceInfo.FamilyOf("6ES7 SIM-01500-VPLC"));
        Assert.Equal("s7-1500", DeviceInfo.FamilyOf("6ES7 516-3AN01-0AB0"));
        Assert.Equal("CPU 1215C DC/DC/DC", DeviceInfo.NameOf("1;6ES7 215-1AG40-0XB0;V4.2"));
        DeviceInfo unknown = DeviceInfo.Parse("1;6ES7 999-9XX99-0AB0;V1.0");
        Assert.Null(unknown.Name);
        Assert.Null(unknown.Family);
        Assert.Null(DeviceInfo.Parse("garbage"));
        Assert.Null(DeviceInfo.Parse("1;;V1.0"));
    }
}
