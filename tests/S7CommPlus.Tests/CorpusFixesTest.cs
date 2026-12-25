using System.Text;
using Xunit;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;



/// <summary>Regression tests for the bugs the s7commplus-lean conformance corpus found.</summary>
public class CorpusFixesTest {
    [Fact]
    public void ObjectNamesAreUtf8ThenLatin1() {
        Assert.Equal("Pumpe_Öl", Replies.BlockName("Pumpe_Öl".JGetBytes(Encoding.UTF8)));
        Assert.Equal("Ö", Replies.BlockName(new byte[] {(byte) 0xd6}));
        Assert.Equal("Mé", Replies.BlockName(new byte[] {0, (byte) 'M', 0, (byte) 0xe9, 0, 0}));
    }

    private static byte[] Explore(int knowhowDatatype, params byte[] knowhow) {
        ByteWriter output = new ByteWriter().VlqU64(0).U8(0xa1).U32(0x8a120001L).VlqU32(2578).VlqU32(0).VlqU32(0);
        output.U8(0xa3).VlqU32(Replies.BLOCK_KNOWHOW_PROTECTED).U8(0).U8(knowhowDatatype).Bytes(knowhow);
        output.U8(0xa3).VlqU32(BlockPropertiesReply.BLOCK_BLOCK_LANGUAGE).U8(0).U8(DataType.UINT).Bytes(0, 4);
        output.U8(0xa3).VlqU32(Replies.BLOCK_UNLINKED).U8(0).U8(DataType.BOOL).Bytes(1);
        return output.U8(0xa2).ToByteArray();
    }

    [Fact]
    public void ProgramObjectsReadLanguageKnowhowAndUnlinked() {
        ProgramObjectEntry unprotected = Replies.ProgramObjects(Explore(DataType.WORD, (byte) 0, (byte) 0)).Get(0);
        Assert.False(unprotected.KnowhowProtected);
        Assert.Equal(4L, unprotected.LanguageCode);
        Assert.Equal("SCL", unprotected.Language);
        Assert.True(unprotected.Unlinked);
        Assert.True(Replies.ProgramObjects(Explore(DataType.WORD, (byte) 1, (byte) 0)).Get(0).KnowhowProtected);
    }

    [Fact]
    public void PythonIntRefusesWhatPythonRefuses() {
        Assert.Equal(1000, BlockInterface.PyInt(" 1_000\n", 10));
        Assert.Equal(255, BlockInterface.PyInt("0x_ff", 16));
        foreach (string bad in J.ListOf("1__0", "_1", "1_", "", "+", "\u00a012")) {
            Assert.True(BlockInterface.PyBigInt(bad, 10) == null, bad);
        }
    }

    [Fact]
    public void AnUnboundNamespacePrefixIsNotWellFormed() {
        Assert.ThrowsAny<S7CommPlusException>(() => Blobs.ParseXml("<a R:ID=\"1\"/>"));
    }

    [Fact]
    public void ShortMessagesSortAsTheReply() {
        Assert.Equal(Connection.Incoming.REPLY, Connection.SortIncoming(new byte[] {0x33}, 1));
        byte[] stale = {0x32, 0, 0, 0, 0, 0, 0, 0, 1, 0};
        Assert.Equal(Connection.Incoming.STALE, Connection.SortIncoming(stale, 2));
        Assert.ThrowsAny<S7CommPlusException>(() => Connection.SortIncoming(new byte[] {0x31, 0, 0, 0, 0, 0, 0, 0, 1, 0}, 1));
    }
}
