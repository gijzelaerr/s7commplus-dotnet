using System.Text;

namespace S7CommPlus.V1SessionKey;


/// <summary>
/// Checks the HMACs of a V3 reply split over several fragments (s7commplus <c>_fragment_hmac.py</c>).
/// The first fragment carries the standard HMAC-SHA256 under the session key. Later ones use, fixed
/// for the whole reply, one of: their own HMAC (independent, accepted from an S7-1200 only),
/// the state-resume chain of real firmware (the HMAC's inner and outer SHA-256 continued over each fragment), or PLCSIM's
/// feed-forward chain (HMAC over the previous tag and the data).
/// </summary>
internal sealed class FragmentHmac {
    private static readonly int[] K = {
        0x428a2f98, 0x71374491, unchecked((int) 0xb5c0fbcf), unchecked((int) 0xe9b5dba5), 0x3956c25b, 0x59f111f1, unchecked((int) 0x923f82a4), unchecked((int) 0xab1c5ed5),
        unchecked((int) 0xd807aa98), 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, unchecked((int) 0x80deb1fe), unchecked((int) 0x9bdc06a7), unchecked((int) 0xc19bf174),
        unchecked((int) 0xe49b69c1), unchecked((int) 0xefbe4786), 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
        unchecked((int) 0x983e5152), unchecked((int) 0xa831c66d), unchecked((int) 0xb00327c8), unchecked((int) 0xbf597fc7), unchecked((int) 0xc6e00bf3), unchecked((int) 0xd5a79147), 0x06ca6351, 0x14292967,
        0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, unchecked((int) 0x81c2c92e), unchecked((int) 0x92722c85),
        unchecked((int) 0xa2bfe8a1), unchecked((int) 0xa81a664b), unchecked((int) 0xc24b8b70), unchecked((int) 0xc76c51a3), unchecked((int) 0xd192e819), unchecked((int) 0xd6990624), unchecked((int) 0xf40e3585), 0x106aa070,
        0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
        0x748f82ee, 0x78a5636f, unchecked((int) 0x84c87814), unchecked((int) 0x8cc70208), unchecked((int) 0x90befffa), unchecked((int) 0xa4506ceb), unchecked((int) 0xbef9a3f7), unchecked((int) 0xc67178f2)
    };

    private enum Mode { UNKNOWN, INDEPENDENT, LEGACY, FEED_FORWARD }

    private readonly byte[] key;
    private byte[] inner;
    private byte[] outer;
    private long innerCount = 64;
    private long outerCount = 64;
    private byte[] last = new byte[0];
    private Mode mode = Mode.UNKNOWN;
    private readonly bool acceptIndependent;

    /// <summary>Checks one reply of a PLC of the given key family.</summary>
    public FragmentHmac(byte[] sessionKey, KeyFamily family) {
        if (sessionKey.Length < 24) {
            throw new ArgumentException("A V3 SessionKey must contain at least 24 bytes");
        }
        key = J.CopyOf(sessionKey, 24);
        acceptIndependent = family == KeyFamily.S7_1200;
    }

    /// <summary>SHA-256 continued from a digest state over data, padded for a total of <c>total</c> bytes.</summary>
    internal static byte[] ContinueSha256(byte[] digest, byte[] data, long total) {
        int[] h = new int[8];
        for (int i = 0; i < 8; i++) {
            h[i] = ((digest[4 * i] & 0xff) << 24) | ((digest[4 * i + 1] & 0xff) << 16) | ((digest[4 * i + 2] & 0xff) << 8)
                    | (digest[4 * i + 3] & 0xff);
        }
        int pad = J.FloorMod(55 - data.Length, 64);
        byte[] raw = new byte[data.Length + 1 + pad + 8];
        Array.Copy(data, 0, raw, 0, data.Length);
        raw[data.Length] = (byte) 0x80;
        long bits = total * 8;
        for (int i = 0; i < 8; i++) {
            raw[raw.Length - 1 - i] = (byte) (bits >>> (8 * i));
        }
        int[] w = new int[64];
        for (int off = 0; off < raw.Length; off += 64) {
            for (int j = 0; j < 16; j++) {
                int p = off + 4 * j;
                w[j] = ((raw[p] & 0xff) << 24) | ((raw[p + 1] & 0xff) << 16) | ((raw[p + 2] & 0xff) << 8) | (raw[p + 3] & 0xff);
            }
            for (int j = 16; j < 64; j++) {
                int wa = w[j - 15];
                int wb = w[j - 2];
                w[j] = w[j - 16] + (J.RotateRight(wa, 7) ^ J.RotateRight(wa, 18) ^ (wa >>> 3)) + w[j - 7]
                        + (J.RotateRight(wb, 17) ^ J.RotateRight(wb, 19) ^ (wb >>> 10));
            }
            int a = h[0], b = h[1], c = h[2], d = h[3], e = h[4], f = h[5], g = h[6], z = h[7];
            for (int j = 0; j < 64; j++) {
                int t1 = z + (J.RotateRight(e, 6) ^ J.RotateRight(e, 11) ^ J.RotateRight(e, 25))
                        + ((e & f) ^ (~e & g)) + K[j] + w[j];
                int t2 = (J.RotateRight(a, 2) ^ J.RotateRight(a, 13) ^ J.RotateRight(a, 22))
                        + ((a & b) ^ (a & c) ^ (b & c));
                z = g;
                g = f;
                f = e;
                e = d + t1;
                d = c;
                c = b;
                b = a;
                a = t1 + t2;
            }
            h[0] += a;
            h[1] += b;
            h[2] += c;
            h[3] += d;
            h[4] += e;
            h[5] += f;
            h[6] += g;
            h[7] += z;
        }
        byte[] output = new byte[32];
        for (int i = 0; i < 8; i++) {
            output[4 * i] = (byte) (h[i] >>> 24);
            output[4 * i + 1] = (byte) (h[i] >>> 16);
            output[4 * i + 2] = (byte) (h[i] >>> 8);
            output[4 * i + 3] = (byte) h[i];
        }
        return output;
    }

    /// <summary>Checks one fragment's <c>20 &lt;tag&gt; &lt;data&gt;</c> and returns the data; throws on a bad tag.</summary>
    public byte[] Verify(byte[] protectedData) {
        if (protectedData.Length < 33 || protectedData[0] != 32) {
            throw new IntegrityFailure("Invalid V3 HMAC prefix");
        }
        byte[] received = J.CopyOfRange(protectedData, 1, 33);
        byte[] data = J.CopyOfRange(protectedData, 33, protectedData.Length);
        if (inner == null) {
            byte[] independent = Bytes.HmacSha256(key, data);
            if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(received, independent)) {
                throw new IntegrityFailure("Invalid V3 HMAC");
            }
            byte[] ipad = new byte[64];
            for (int i = 0; i < 64; i++) {
                ipad[i] = (byte) ((i < key.Length ? key[i] : 0) ^ 0x36);
            }
            inner = Bytes.Sha256(ipad, data);
            outer = independent;
            innerCount += data.Length;
            outerCount += 32;
            last = received;
            return data;
        }
        if (mode == Mode.INDEPENDENT) {
            Check(received, Bytes.HmacSha256(key, data));
            last = received;
            return data;
        }
        if (mode == Mode.FEED_FORWARD) {
            Check(received, Bytes.HmacSha256(key, last, data));
            last = received;
            return data;
        }
        long nextInnerCount = innerCount + data.Length;
        long nextOuterCount = outerCount + 32;
        byte[] nextInner = ContinueSha256(inner, data, nextInnerCount);
        byte[] nextOuter = ContinueSha256(outer, nextInner, nextOuterCount);
        if (mode == Mode.LEGACY) {
            Check(received, nextOuter);
        } else if (acceptIndependent && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(received, Bytes.HmacSha256(key, data))) {
            mode = Mode.INDEPENDENT;
            last = received;
            return data;
        } else if (System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(received, nextOuter)) {
            mode = Mode.LEGACY;
        } else if (System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(received, Bytes.HmacSha256(key, last, data))) {
            mode = Mode.FEED_FORWARD;
            last = received;
            return data;
        } else {
            throw new IntegrityFailure("Invalid V3 continuation HMAC");
        }
        inner = nextInner;
        outer = nextOuter;
        innerCount = nextInnerCount;
        outerCount = nextOuterCount;
        last = received;
        return data;
    }

    private static void Check(byte[] received, byte[] expected) {
        if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(received, expected)) {
            throw new IntegrityFailure("Invalid V3 continuation HMAC");
        }
    }

    /// <summary>A tag that does not match.</summary>
    public sealed class IntegrityFailure : Exception {

        internal IntegrityFailure(string message) : base(message) {
        }
    }
}
