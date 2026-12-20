using System.Text;
using Xunit;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;



/// <summary>Browse helpers against values s7commplus computes (vectors from its codec and typeinfo modules).</summary>
public class BrowseTest {
    private static string Hex(byte[] data) {
        return ByteWriter.Hex(data);
    }

    private static byte[] Unhex(string text) {
        return ByteWriter.Unhex(text);
    }

    [Fact]
    public void TypedValuesMatchPython() {
        Assert.Equal("0007ff9c", Hex(Requests.TypedValue(7, Unhex("ff9c"))));
        Assert.Equal("00087e", Hex(Requests.TypedValue(8, Unhex("fffffffe"))));
        Assert.Equal("000887c440", Hex(Requests.TypedValue(8, Unhex("0001e240"))));
        Assert.Equal("000487c440", Hex(Requests.TypedValue(4, Unhex("0001e240"))));
        Assert.Equal("0005c08080808080808001", Hex(Requests.TypedValue(5, Unhex("8000000000000001"))));
        Assert.Equal("0009ffc080808080808000", Hex(Requests.TypedValue(9, Unhex("ff00000000000000"))));
        Assert.Equal("00118064", Hex(Requests.TypedValue(17, Unhex("0000000000000064"))));
        Assert.Equal("000e3fc00000", Hex(Requests.TypedValue(14, Unhex("3fc00000"))));
        Assert.Equal("00140003010203", Hex(Requests.TypedValue(20, Unhex("010203"))));
        Assert.Equal("001904fe026869", Hex(Requests.TypedValue(25, Unhex("fe026869"))));
        Assert.Equal("0015026869", Hex(Requests.TypedValue(21, Unhex("6869"))));
        Assert.Equal("000101", Hex(Requests.TypedValue(1, Unhex("01"))));
        Assert.Equal("1002040a026869", Hex(Requests.ArrayValue(2, Unhex("0a026869"))));
        Assert.Equal("100303000a00020068", Hex(Requests.ArrayValue(3, Unhex("000a00020068"))));
        Assert.ThrowsAny<ArgumentException>(() => Requests.TypedValue(7, Unhex("01")));
        Assert.ThrowsAny<ArgumentException>(() => Requests.ArrayValue(3, Unhex("010203")));
    }

    [Fact]
    public void SizesMatchPython() {
        // s7commplus typeinfo.datatype_size(code, string_len=7) for every Softdatatype.
        string python = "0:0,1:1,2:1,3:1,4:2,5:2,6:4,7:4,8:4,9:2,10:4,11:4,12:2,14:8,15:0,16:0,17:0,18:0,19:9,20:6,21:0,22:10,23:0,24:0,25:0,26:0,28:0,29:0,40:1,48:8,49:8,50:8,51:8,52:1,53:2,54:4,55:1,61:2,62:18,63:0,64:8,65:8,66:8,67:12,96:10,128:4,129:4,130:4,134:4,144:2,145:2,146:2,147:2,148:2,149:2,150:2,151:2,152:2,153:2,154:2,155:2,156:2,160:2,161:2,162:2,163:2,164:2,168:2,169:2,170:2,171:4,173:2,174:2,175:2,192:2,193:2,195:2,196:2,197:2,200:1,201:4,208:2,209:2,210:2";
        foreach (string pair in python.JSplit(",")) {
            string[] kv = pair.JSplit(":");
            int id = J.ParseInt(kv[0]);
            TestAssert.Equal(J.ParseInt(kv[1]), Softdatatype.Size(id, 7), "softdatatype " + id);
        }
    }

    [Fact]
    public void SymbolicAddressPicksTheSubArea() {
        Assert.Equal("0088d0b8800602937609", Hex(Requests.SymbolicAddress(0x8a0e0006L, J.ListOf(9L), 0).Bytes));
        Assert.Equal("0052019d18", Hex(Requests.SymbolicAddress(82, new List<long>(), 0).Bytes));
    }

    [Fact]
    public void MalformedTypeInfoIsRefused() {
        // A container object whose child type object is cut inside its vartype list.
        byte[] reply = Unhex("00" + "a100000219" + "8416" + "00" + "00" + "a192000029" + "837f" + "00" + "00" + "ab" + "0010" + "00000000");
        Assert.ThrowsAny<S7CommPlusException>(() => TypeInfoTree.ExtractTypeInfoObjects(reply));
        Assert.Empty(TypeInfoTree.ExtractTypeInfoObjects(Unhex("00")));
    }
}
