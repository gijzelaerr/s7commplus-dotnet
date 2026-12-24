using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;


/// <summary>
/// Reads S7CommPlus messages from a byte stream, reassembling replies a PLC splits over several
/// fragments: each fragment is <c>72 VER LEN DATA</c>, and only the last one is followed by the
/// trailer <c>72 VER 00 00</c> (s7commplus <c>SessionCore._reassemble</c>). SystemEvents between
/// fragments are checked and skipped.
/// </summary>
sealed class FrameReader {
    internal const int MAX_BYTES = 16 * 1024 * 1024;
    internal const int MAX_FRAGMENTS = 4096;
    internal const int MAX_SYSTEM_EVENTS = 16;

    /// <summary>One message: the frame version and its data, fragments joined.</summary>
    internal sealed record Message(int Version, byte[] Data) {}

    /// <summary>Called with each fragment's data before it is joined, to authenticate it.</summary>
    internal delegate byte[] FragmentCheck(int version, byte[] fragment);

    private readonly Link link;
    private byte[] buffer = new byte[0];
    private int start;

    internal FrameReader(Link link) {
        this.link = link;
    }

    internal void Clear() {
        buffer = new byte[0];
        start = 0;
    }

    private void Need(int count) {
        while (buffer.Length - start < count) {
            byte[] chunk = link.Receive();
            byte[] joined = J.CopyOf(J.CopyOfRange(buffer, start, buffer.Length), buffer.Length - start + chunk.Length);
            Array.Copy(chunk, 0, joined, buffer.Length - start, chunk.Length);
            buffer = joined;
            start = 0;
        }
    }

    private byte[] Take(int count) {
        Need(count);
        byte[] result = J.CopyOfRange(buffer, start, start + count);
        start += count;
        return result;
    }

    private int At(int index) {
        return buffer[start + index] & 0xff;
    }

    /// <summary>Reads the next message; <c>check</c> may verify or transform each fragment's data.</summary>
    internal Message Read(FragmentCheck? check) {
        return Read(check, false)!;
    }

    /// <summary>
    /// As <c>Read</c>, for a client that waits for no reply: null when only SystemEvents had arrived, so
    /// that the client does not wait for a message that need not follow.
    /// </summary>
    internal Message? ReadUnsolicited(FragmentCheck? check) {
        return Read(check, true);
    }

    private Message? Read(FragmentCheck? check, bool unsolicited) {
        MemoryStream data = new MemoryStream();
        int fragments = 0;
        int systemEvents = 0;
        int version = -1;
        while (true) {
            Need(4);
            if (At(0) != Protocol.PROTOCOL_ID) {
                throw new S7CommPlusException(J.Format("Expected S7CommPlus fragment header (0x72), got 0x%02x", At(0)));
            }
            int fragmentVersion = At(1);
            int length = (At(2) << 8) | At(3);
            if (fragmentVersion == Protocol.SYSTEM_EVENT) {
                start += 4;
                byte[] evt = Take(length);
                SystemEvents.Check(evt);
                if (++systemEvents > MAX_SYSTEM_EVENTS) {
                    throw new S7CommPlusException("Too many S7CommPlus SystemEvents while waiting for a response");
                }
                SkipTrailer(Protocol.SYSTEM_EVENT);
                if (unsolicited && version < 0 && Drained()) {
                    return null;
                }
                continue;
            }
            if (version < 0) {
                version = fragmentVersion;
            } else if (fragmentVersion != version) {
                throw new S7CommPlusException("S7CommPlus response changed fragment version from " + version + " to "
                        + fragmentVersion);
            }
            start += 4;
            if (length == 0) {
                break;
            }
            byte[] fragment = Take(length);
            data.Write(check == null ? fragment : check(version, fragment));
            fragments++;
            if (fragments > MAX_FRAGMENTS || data.Length > MAX_BYTES) {
                throw new S7CommPlusException("Reassembled response exceeds limits");
            }
            Need(4);
            if (At(0) == Protocol.PROTOCOL_ID && At(1) == version && At(2) == 0 && At(3) == 0) {
                start += 4;
                break;
            }
        }
        return new Message(version, data.ToArray());
    }

    /// <summary>Whether every byte received so far has been read.</summary>
    internal bool Drained() {
        return start == buffer.Length;
    }

    /// <summary>Consumes a <c>72 VER 00 00</c> trailer if one is already buffered.</summary>
    private void SkipTrailer(int version) {
        if (buffer.Length - start >= 4 && At(0) == Protocol.PROTOCOL_ID && At(1) == version && At(2) == 0 && At(3) == 0) {
            start += 4;
        }
    }
}
