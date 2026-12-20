using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>
/// One tag that <c>Client.Browse()</c> lists, with the fields of s7commplus <c>Browse()</c>:
/// the symbolic name, the access sequence (hex: the access area, then the LIDs), the software
/// datatype, the optimized and standard-access byte and bit offsets, the symbol CRC, the array
/// dimensions it sits in and the declared length of a STRING or WSTRING.
/// </summary>
public sealed record Tag(string Name, string AccessSequence, int Softdatatype, long OptAddress, int OptBitOffset, long NonoptAddress, long NonoptBitOffset, long SymbolCrc, List<Tag.Dimension> ArrayDimensions, int StringLength) {

    /// <summary>One array dimension: its lower bound and element count.</summary>
    public sealed record Dimension(long LowerBound, long ElementCount) {}


    /// <summary>The datatype name s7commplus reports, or the id in decimal when unknown.</summary>
    public string DataType { get {
        return S7CommPlus.Softdatatype.Name(Softdatatype);
    } }

    private long[] Parts() {
        string[] text = AccessSequence.JSplit("\\.", -1);
        if (text.Length < 2) {
            throw new ArgumentException("Tag " + Name + " has an invalid access sequence");
        }
        long[] parts = new long[text.Length];
        for (int i = 0; i < text.Length; i++) {
            if (text[i].IsEmpty()) {
                throw new ArgumentException("Tag " + Name + " has an invalid access sequence");
            }
            parts[i] = J.ParseLong(text[i], 16);
        }
        return parts;
    }

    /// <summary>The access area: a data block's RID, or a native area's.</summary>
    public long AccessArea { get {
        return Parts()[0];
    } }

    /// <summary>The LID path below the access area.</summary>
    public List<long> Lids { get {
        long[] parts = Parts();
        List<long> lids = new();
        for (int i = 1; i < parts.Length; i++) {
            lids.Add(parts[i]);
        }
        return lids;
    } }

    /// <summary>
    /// This tag's raw bytes as a .NET value (<c>Values.Decode</c>); bytes that are not a value
    /// of its type come back unchanged.
    /// </summary>
    public object DecodeValue(byte[] raw) {
        return Values.Decode(Softdatatype, raw);
    }

    /// <summary>
    /// A .NET value as this tag's raw bytes (<c>Values.Encode</c>), in the layout
    /// <c>Client.ReadTags</c> returns and <c>Client.WriteTags</c> takes.
    /// </summary>
    public byte[] EncodeValue(object value) {
        return Values.Encode(Softdatatype, value, StringLength);
    }
}
