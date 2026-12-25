using BigInteger = Org.BouncyCastle.Math.BigInteger;

namespace S7CommPlus.V1SessionKey;

/// <summary>
/// An integer modulo 2^160 - 47, the field of <see cref="Curve"/>, in three limbs. BouncyCastle's
/// BigInteger divides to reduce, which made a V1 SessionKey handshake take 20 ms. Values stay below
/// 2^160 and are only reduced fully by <see cref="ToBigInteger"/>.
/// </summary>
readonly struct Field160 {
    private const ulong Fold = 47; // 2^160 = 47 modulo the prime
    private const ulong TopMask = 0xffffffff;

    private readonly ulong _a, _b, _c; // little-endian; _c holds 32 bits

    private Field160(ulong a, ulong b, ulong c) {
        _a = a;
        _b = b;
        _c = c;
    }

    internal static readonly Field160 Zero = new(0, 0, 0);
    internal static readonly Field160 One = new(1, 0, 0);

    /// <summary>A value of 0 up to 2^160 - 1.</summary>
    internal static Field160 From(BigInteger value) {
        byte[] le = Bytes.ToLe(value, 24);
        return new Field160((ulong) Bytes.LeLong(le, 0), (ulong) Bytes.LeLong(le, 8), (ulong) Bytes.LeLong(le, 16));
    }

    internal BigInteger ToBigInteger() {
        byte[] le = new byte[20];
        Bytes.PutLeLong(le, 0, (long) _a);
        Bytes.PutLeLong(le, 8, (long) _b);
        Bytes.PutLeInt(le, 16, (long) _c);
        return Bytes.Le(le).Mod(Curve.P);
    }

    /// <summary>Folds the bits from 160 up (in c) back into a value below 2^160.</summary>
    private static Field160 Carry(ulong a, ulong b, ulong c) {
        while (c > TopMask) {
            UInt128 t = (UInt128) a + (c >> 32) * Fold;
            a = (ulong) t;
            t = (UInt128) b + (ulong) (t >> 64);
            b = (ulong) t;
            c = (c & TopMask) + (ulong) (t >> 64);
        }
        return new Field160(a, b, c);
    }

    public static Field160 operator +(in Field160 x, in Field160 y) {
        UInt128 t = (UInt128) x._a + y._a;
        ulong a = (ulong) t;
        t = (t >> 64) + x._b + y._b;
        return Carry(a, (ulong) t, x._c + y._c + (ulong) (t >> 64));
    }

    /// <summary>x + 2p - y: 2p is over 2^160, so nothing goes below zero.</summary>
    public static Field160 operator -(in Field160 x, in Field160 y) {
        UInt128 t = (UInt128) x._a + (ulong.MaxValue - 2 * Fold + 1);
        ulong a = (ulong) t;
        ulong carry = (ulong) (t >> 64);
        ulong borrow = a < y._a ? 1UL : 0;
        a -= y._a;
        t = (UInt128) x._b + ulong.MaxValue + carry;
        ulong b = (ulong) t;
        carry = (ulong) (t >> 64);
        UInt128 owed = (UInt128) y._b + borrow;
        borrow = b < owed ? 1UL : 0;
        b -= (ulong) owed;
        return Carry(a, b, x._c + 0x1_ffff_ffff + carry - y._c - borrow);
    }

    public static Field160 operator *(in Field160 x, in Field160 y) {
        // the product in five limbs
        UInt128 t = (UInt128) x._a * y._a;
        ulong r0 = (ulong) t;
        t >>= 64;
        UInt128 u = (UInt128) x._a * y._b;
        UInt128 v = (UInt128) x._b * y._a;
        t += (ulong) u;
        t += (ulong) v;
        ulong r1 = (ulong) t;
        t = (t >> 64) + (u >> 64) + (v >> 64);
        t += (UInt128) x._a * y._c;
        t += (UInt128) x._c * y._a;
        u = (UInt128) x._b * y._b;
        t += (ulong) u;
        ulong r2 = (ulong) t;
        t = (t >> 64) + (u >> 64) + (UInt128) x._b * y._c + (UInt128) x._c * y._b;
        ulong r3 = (ulong) t;
        ulong r4 = (ulong) (t >> 64) + x._c * y._c;
        // what lies from bit 160 up, times 47, on top of what lies below
        t = (UInt128) ((r2 >> 32) | (r3 << 32)) * Fold + r0;
        ulong a = (ulong) t;
        t = (UInt128) ((r3 >> 32) | (r4 << 32)) * Fold + r1 + (ulong) (t >> 64);
        return Carry(a, (ulong) t, (r2 & TopMask) + (r4 >> 32) * Fold + (ulong) (t >> 64));
    }
}
