#nullable enable

namespace S7CommPlus;

/// <summary>One dimension of the array a tag sits in.</summary>
/// <param name="LowerBound">The first index, as declared.</param>
/// <param name="Length">How many elements the dimension has.</param>
public sealed record ArrayDimension(long LowerBound, long Length);

/// <summary>A variable of the PLC program with a value of its own, as <see cref="S7CommPlusClient.BrowseAsync"/> lists it.</summary>
/// <param name="Name">The symbolic name, such as <c>Motors.speed[1]</c>.</param>
/// <param name="AccessSequence">The address in hexadecimal: the access area, then the LIDs, separated by dots.</param>
/// <param name="DataTypeId">The number of the PLC data type; <see cref="DataType"/> is its name.</param>
/// <param name="OptimizedOffset">The byte offset in a data block with optimized access.</param>
/// <param name="OptimizedBitOffset">The bit within that byte.</param>
/// <param name="StandardOffset">The byte offset in a data block with standard access.</param>
/// <param name="StandardBitOffset">The bit within that byte.</param>
/// <param name="SymbolCrc">The checksum the PLC keeps of the symbol.</param>
/// <param name="ArrayDimensions">The dimensions of the arrays the tag sits in, outermost first.</param>
/// <param name="StringLength">The declared length of a STRING or WSTRING.</param>
public sealed record Tag(string Name, string AccessSequence, int DataTypeId, long OptimizedOffset, int OptimizedBitOffset,
        long StandardOffset, int StandardBitOffset, uint SymbolCrc, IReadOnlyList<ArrayDimension> ArrayDimensions, int StringLength) {
    /// <summary>The flags of the declaration as the PLC sends them: the attributes, and those with the bit offsets.</summary>
    internal (int Attributes, int BitOffset) DeclaredFlags { get; init; }

    /// <summary>
    /// Whether the value is kept when the CPU loses power. This and the next three are what TIA Portal's block editor shows
    /// for the tag. For one inside a struct, UDT, array or FB instance they are those of the block's own member.
    /// </summary>
    public bool Retain => (DeclaredFlags.BitOffset & 0x80) != 0;

    /// <summary>"Accessible from HMI/OPC UA/Web API".</summary>
    public bool Accessible => (DeclaredFlags.Attributes & 0x200) != 0;

    /// <summary>"Writable from HMI/OPC UA/Web API". The PLC does not refuse a write without it.</summary>
    public bool Writable => (DeclaredFlags.Attributes & 0x600) == 0x200;

    /// <summary>"Visible in HMI engineering".</summary>
    public bool Visible => (DeclaredFlags.Attributes & 0xa00) == 0xa00;

    /// <summary>The name of the PLC data type, such as <c>INT</c>, or its number when unknown.</summary>
    public string DataType => Softdatatype.Name(DataTypeId);

    /// <summary>The access area: that of a data block, or of the inputs, outputs or markers.</summary>
    public uint AccessArea => Address()[0];

    /// <summary>The path of LIDs below the access area.</summary>
    public IReadOnlyList<uint> Lids => Address()[1..];

    private uint[] Address() => ParseAccessSequence(AccessSequence);

    internal static uint[] ParseAccessSequence(string text) {
        string[] parts = text.Split('.');
        uint[] address = new uint[parts.Length];
        for (int i = 0; i < parts.Length; i++) {
            if (parts.Length < 2 || !uint.TryParse(parts[i], System.Globalization.NumberStyles.AllowHexSpecifier,
                    System.Globalization.CultureInfo.InvariantCulture, out address[i])) {
                throw new ArgumentException("Not an access area and one or more LIDs in hexadecimal: " + text);
            }
        }
        return address;
    }

    /// <summary>
    /// The value in this tag's raw bytes, as <see cref="S7CommPlusClient.ReadValueAsync"/> returns it; bytes that hold no
    /// value of its type come back unchanged.
    /// </summary>
    public object DecodeValue(byte[] raw) => Values.Decode(DataTypeId, raw);

    /// <summary>A value as this tag's raw bytes, for <see cref="S7CommPlusClient.WriteTagAsync"/>.</summary>
    /// <exception cref="ArgumentException">The tag cannot hold the value.</exception>
    public byte[] EncodeValue(object value) => Values.Encode(DataTypeId, value, StringLength);
}
