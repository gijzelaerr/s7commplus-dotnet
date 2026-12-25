using BigInteger = Org.BouncyCastle.Math.BigInteger;
using System.Text;

namespace S7CommPlus.V1SessionKey;


/// <summary>
/// The 160-bit curve of the real-PLC seed: x-only Montgomery ladder (s7commplus
/// <c>real_plc/curve.py</c>).
/// </summary>
static class Curve {
    internal static readonly BigInteger P = BigInteger.One.ShiftLeft(160).Subtract(BigInteger.ValueOf(47));
    internal static readonly BigInteger A = BigInteger.ValueOf(-1);
    internal static readonly BigInteger B = new BigInteger("1449645187308234845829387212745771000333948893775");
    internal static readonly BigInteger GENERATOR_X = new BigInteger("714668573965719583546219668104776227916546378894");
    internal static readonly BigInteger SCALAR_MASK = new BigInteger("1420962935476778860636191118003057742366462993480");
    private static readonly Field160 FourB = Field160.From(B.ShiftLeft(2).Mod(P));

    private static (Field160 X, Field160 Z) Dbl(in Field160 x, in Field160 z) {
        Field160 xx = x * x;
        Field160 zz = z * z;
        Field160 xz = x * z;
        Field160 sum = xx + zz; // A is -1
        Field160 fourBzz = FourB * zz;
        Field160 first = sum * sum - (fourBzz + fourBzz) * xz;
        Field160 half = xz * (xx - zz);
        half += half;
        return (first, half + half + fourBzz * zz);
    }

    private static (Field160 X, Field160 Z) Add(in Field160 x1, in Field160 z1, in Field160 x2, in Field160 z2, in Field160 difference) {
        Field160 a = x1 * z2;
        Field160 b = x2 * z1;
        Field160 z1z2 = z1 * z2;
        Field160 cross = a - b;
        Field160 crossSquared = cross * cross;
        Field160 half = (a + b) * (x1 * x2 - z1z2); // A is -1
        return (half + half + FourB * (z1z2 * z1z2) - difference * crossSquared, crossSquared);
    }

    internal static BigInteger XMultiply(BigInteger scalar, BigInteger x) {
        if (scalar.SignValue < 0) {
            throw new ArgumentException("scalar must be non-negative");
        }
        Field160 affine = Field160.From(x.Mod(P));
        var low = (X: Field160.One, Z: Field160.Zero);
        var high = (X: affine, Z: Field160.One);
        for (int bit = scalar.BitLength - 1; bit >= 0; bit--) {
            var total = Add(low.X, low.Z, high.X, high.Z, affine);
            if (scalar.TestBit(bit)) {
                low = total;
                high = Dbl(high.X, high.Z);
            } else {
                high = total;
                low = Dbl(low.X, low.Z);
            }
        }
        BigInteger z = low.Z.ToBigInteger();
        return z.SignValue == 0 ? BigInteger.Zero : low.X.ToBigInteger().Multiply(z.ModInverse(P)).Mod(P);
    }

    internal static BigInteger LadderScalar(byte[] random) {
        return Bytes.Le(random, 0, 20).Xor(SCALAR_MASK);
    }
}
