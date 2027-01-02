#nullable enable

namespace S7CommPlus;

/// <summary>
/// All values of a data block at one moment, as TIA Portal's "Snapshot of the actual values" and "Load snapshots as
/// actual values" move them. They are the PLC's own bytes, which fit only a data block with the same number and layout.
/// </summary>
/// <remarks>To keep one, store all of its properties.</remarks>
/// <param name="Number">The number of the data block.</param>
/// <param name="TypeInfoRid">With <paramref name="LayoutStamp"/>, tells whether a block still has the layout of the snapshot.</param>
/// <param name="LayoutStamp">See <paramref name="TypeInfoRid"/>.</param>
/// <param name="Classic">The values with a fixed place: all of a block with standard access.</param>
/// <param name="Retain">The retentive values of a block with optimized access.</param>
/// <param name="Volatile">The other values of a block with optimized access.</param>
public sealed record DataBlockSnapshot(int Number, uint TypeInfoRid, ulong LayoutStamp, byte[] Classic, byte[] Retain, byte[] Volatile) {
    // s7commplus snapshot.py has the captures these come from.
    internal const long DB_VALUE_INITIAL = 2548;
    internal const long SESSION_COLLABORATION_TOKEN = 1845;
    internal const long TYPE_INFO = 1;
    internal const long LAYOUT_STAMP = 6;
    internal const long SIZE = 0xfffffff9L;

    /// <summary>The id below the block's values and the name of each part.</summary>
    internal static readonly (long Id, string Name)[] PARTS = [(3, "classic"), (4, "retain"), (5, "volatile")];

    /// <summary>The values of each of <see cref="PARTS"/>.</summary>
    internal byte[][] Parts() => [Classic, Retain, Volatile];

    /// <summary>The value of a GetVarSubStreamed reply: the return value, a zero byte and one scalar of a datatype.</summary>
    internal static PValue ValueOf(byte[] reply, int datatype, string operation) {
        int offset = Replies.CheckReturnValue(reply, operation);
        try {
            ByteReader input = new(reply, offset, reply.Length);
            if (input.U16() != 0 || input.U8() != datatype) {
                throw DecodeException.Invalid(J.Format("expected datatype 0x%02X", datatype));
            }
            return PValue.DecodeBody(datatype, input);
        } catch (DecodeException e) {
            throw new S7CommPlusException(operation + ": " + e.Message, e);
        }
    }
}
