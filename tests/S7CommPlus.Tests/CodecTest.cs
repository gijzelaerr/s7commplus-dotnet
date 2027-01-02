using System.Text;
using Xunit;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;



public class CodecTest {
    private static byte[] Hex(string text) {
        return ByteWriter.Unhex(text.Replace(" ", ""));
    }

    [Fact]
    public void VlqEncodersMatchPython() {
        // Values and encodings from s7commplus tests/test_vlq.py and the encoder's branches.
        Assert.Equal("00", ByteWriter.Hex(Vlq.EncodeUInt32(0)));
        Assert.Equal("7f", ByteWriter.Hex(Vlq.EncodeUInt32(127)));
        Assert.Equal("8100", ByteWriter.Hex(Vlq.EncodeUInt32(128)));
        Assert.Equal("8fffffff7f", ByteWriter.Hex(Vlq.EncodeUInt32(0xffffffffL)));
        Assert.Equal("40", ByteWriter.Hex(Vlq.EncodeInt32(-64)));
        Assert.Equal("ff3f", ByteWriter.Hex(Vlq.EncodeInt32(-65)));
        Assert.Equal("8040", ByteWriter.Hex(Vlq.EncodeInt32(64)));
        Assert.Equal("ffffffffffffffffff", ByteWriter.Hex(Vlq.EncodeUInt64(-1L)));
        Assert.Equal("7f", ByteWriter.Hex(Vlq.EncodeInt64(-1L)));
        Assert.Equal("c08080808080808000", ByteWriter.Hex(Vlq.EncodeInt64(long.MinValue)));
    }

    [Fact]
    public void VlqRoundTrips() {
        Random random = new Random(1);
        for (int i = 0; i < 20000; i++) {
            long value = random.NextInt64() >> random.Next(64);
            long u32 = value & 0xffffffffL;
            byte[] e = Vlq.EncodeUInt32(u32);
            Assert.Equal(new Vlq.Decoded(u32, e.Length), Vlq.DecodeUInt32(e, 0));
            e = Vlq.EncodeUInt64(value);
            Assert.Equal(new Vlq.Decoded(value, e.Length), Vlq.DecodeUInt64(e, 0));
            e = Vlq.EncodeInt32((int) value);
            Assert.Equal(new Vlq.Decoded((int) value, e.Length), Vlq.DecodeInt32(e, 0));
            e = Vlq.EncodeInt64(value);
            Assert.Equal(new Vlq.Decoded(value, e.Length), Vlq.DecodeInt64(e, 0));
        }
    }

    [Fact]
    public void PvalueRoundTrips() {
        List<PValue> values = J.ListOf<PValue>(PValue.NullValue(), PValue.Of(DataType.BOOL, 1), PValue.Of(DataType.INT, 0xfffe),
                PValue.Of(DataType.DINT, -5), PValue.Of(DataType.LINT, long.MinValue), PValue.Of(DataType.ULINT, -1L),
                PValue.Of(DataType.REAL, BitConverter.SingleToInt32Bits(1.5f) & 0xffffffffL), PValue.Wstring("Grüße"),
                PValue.Blob(0, Hex("010203")), PValue.TypedBlob(5, 0x1122334455667788L, 0x83, Hex("aa")),
                PValue.TypedBlob(1848, 0, 0, Hex("8e39001400008e3a00140002aabb"))); // flags 0: members
        foreach (PValue value in values) {
            ByteReader input = new ByteReader(value.Encode());
            Assert.Equal(value, PValue.Decode(input));
            input.Finish();
        }
        byte[] members = values[^1].Encode();
        for (int size = 0; size < members.Length; size++) {
            Assert.ThrowsAny<DecodeException>(() => PValue.Decode(new ByteReader(members[..size])));
        }
        Assert.Equal(Hex("fffffffb"), PValue.Of(DataType.DINT, -5).RawBytes());
        Assert.ThrowsAny<DecodeException>(() => PValue.Decode(new ByteReader(Hex("1001"))));
        Assert.ThrowsAny<DecodeException>(() => PValue.Decode(new ByteReader(Hex("0014050000000000000000"))));
    }

    [Fact]
    public void TreeRoundTrip() {
        List<Item> items = J.ListOf<Item>(new Item.ObjectStart(211, 287, 0, 0, 0),
                new Item.Attribute(233, new Value.Scalar(PValue.Wstring("s7commplus"))),
                new Item.AttributeStruct(306, 314),
                new Item.Member(315, new Value.Scalar(PValue.Udint(1))),
                new Item.MemberStruct(316, 99),
                new Item.StructEnd(),
                new Item.StructEnd(),
                new Item.Attribute(303, new Value.Array(DataType.USINT, Hex("0102"))),
                new Item.ObjectStart(211, 255, 0, 7, 1),
                new Item.Relation(5, 0x8a0e0001L),
                new Item.ObjectEnd(),
                new Item.ObjectEnd());
        byte[] encoded = Item.EncodeAll(items);
        ByteReader input = new ByteReader(ByteWriter.Concat(encoded, Hex("ff")));
        Assert.Equal(items, Item.DecodeTree(input));
        Assert.Equal(encoded.Length, input.Offset);
        Assert.Equal(3, ObjectTree.TopAttributes(items).Size());
        Assert.ThrowsAny<DecodeException>(() => Item.DecodeTree(new ByteReader(Hex("a2"))));
        Assert.ThrowsAny<DecodeException>(() => Item.DecodeTree(new ByteReader(J.CopyOf(encoded, 20))));
    }

    [Fact]
    public void LegitimationMode() {
        Assert.Equal(Legitimation.Mode.LEGACY, Legitimation.DecideMode("1;6ES7 512-1CK01-0AB0;V2.9"));
        Assert.Equal(Legitimation.Mode.NEW, Legitimation.DecideMode("1;6ES7 512-1CK01-0AB0;V3.1"));
        Assert.Equal(null, Legitimation.DecideMode("1;6ES7 214-1AG40-0XB0;V4.2"));
        // S7-1200 G2, SIPLUS RAIL and SINUMERIK ONE numbers of TIA Portal V21.1's catalog.
        string[][] modes = {
            new[] {"1;6ES7 212-1AE50-0XB0 ;V1.0", "NEW"}, new[] {"1;6ES7 216-1AL51-0XB0;V4.2", "NEW"},
            new[] {"1;6ES7 217-1AM51-0XB0 ;V4.2", "NEW"}, new[] {"1;6AG1 214-1AH50-7XB0;V4.2", "NEW"},
            new[] {"1;6AG1 214-1AF50-2XB0;V4.2", "NEW"}, new[] {"1;6AG2 214-1HH50-4XB0;V4.1", "NEW"},
            new[] {"1; 6ag1 214-1ah50-7xb0;V4.2", "NEW"}, new[] {"1;6AG2 212-1AE40-1XB0;V4.2", null},
            new[] {"1;6AG2 214-1AG40-1XB0;V4.7", "NEW"}, new[] {"1;6AG2 516-3FP03-4AB0;V3.0", "LEGACY"},
            new[] {"1;6AG2 516-3FP03-4AB0;V4.2", "NEW"}, new[] {"1;6AG1 214-1AG40-2XB0;V4.2", null},
            new[] {"1;60S7 212-1AE50-0XB0 ;V1.0", null}, new[] {"1;6FC5 518-4FP00-5AB1;V3.1", "NEW"},
            new[] {"1;6FC5 317-4AA01-0AB0;V2.9", "LEGACY"}, new[] {"1;6FC5 371-0AA30-0AA0;V3.1", null},
        };
        foreach (string[] row in modes) {
            Legitimation.Mode? expected = row[1] == null ? null : Enum.Parse<Legitimation.Mode>(row[1]);
            TestAssert.Equal(expected, Legitimation.DecideMode(row[0]), row[0]);
        }
        Assert.Equal(Legitimation.Mode.NEW, Legitimation.DecideMode("1;6ES7 212-1AE50-0XB0;V1.0"));
    }

    [Fact]
    public void DeeplyNestedStructsAreRefused() {
        byte[] Nested(int depth) {
            ByteWriter output = new ByteWriter();
            for (int i = 0; i < depth; i++) {
                output.U8(0).U8(DataType.STRUCT).U32(1).U8(1); // struct id 1, member key 1
            }
            output.U8(0).U8(DataType.USINT).U8(7);
            return output.Bytes(new byte[depth]).ToByteArray();
        }
        Assert.Equal(new byte[] {7}, RawValues.Decode(Nested(64), 0).Bytes);
        Assert.Throws<DecodeException>(() => RawValues.Decode(Nested(65), 0));
        Assert.Throws<DecodeException>(() => RawValues.Decode(Nested(100_000), 0));
    }
}
