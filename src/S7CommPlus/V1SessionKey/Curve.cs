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
    private static readonly BigInteger TWO = BigInteger.Two;
    private static readonly BigInteger FOUR = BigInteger.ValueOf(4);
    private static readonly BigInteger EIGHT = BigInteger.ValueOf(8);


    private static BigInteger[] Dbl(BigInteger x, BigInteger z) {
        BigInteger xx = x.Multiply(x).Mod(P);
        BigInteger zz = z.Multiply(z).Mod(P);
        BigInteger first = xx.Subtract(A.Multiply(zz)).Pow(2).Subtract(EIGHT.Multiply(B).Multiply(x).Multiply(z).Multiply(zz));
        BigInteger second = FOUR.Multiply(z).Multiply(x.Multiply(xx).Add(A.Multiply(x).Multiply(zz)).Add(B.Multiply(z).Multiply(zz)));
        return new BigInteger[] {first, second};
    }

    private static BigInteger[] Add(BigInteger x1, BigInteger z1, BigInteger x2, BigInteger z2, BigInteger difference) {
        BigInteger cross = x1.Multiply(z2).Subtract(x2.Multiply(z1));
        BigInteger z1z2 = z1.Multiply(z2);
        BigInteger first = TWO.Multiply(x1.Multiply(z2).Add(x2.Multiply(z1))).Multiply(x1.Multiply(x2).Add(A.Multiply(z1z2)))
                .Add(FOUR.Multiply(B).Multiply(z1z2.Pow(2)))
                .Subtract(difference.Multiply(cross).Multiply(cross));
        return new BigInteger[] {first, cross.Multiply(cross)};
    }

    internal static BigInteger XMultiply(BigInteger scalar, BigInteger x) {
        if (scalar.SignValue < 0) {
            throw new ArgumentException("scalar must be non-negative");
        }
        x = x.Mod(P);
        BigInteger[] low = {BigInteger.One, BigInteger.Zero};
        BigInteger[] high = {x, BigInteger.One};
        for (int bit = scalar.BitLength - 1; bit >= 0; bit--) {
            BigInteger[] total = Add(low[0], low[1], high[0], high[1], x);
            if (scalar.TestBit(bit)) {
                low = total;
                high = Dbl(high[0], high[1]);
            } else {
                high = total;
                low = Dbl(low[0], low[1]);
            }
            low = new BigInteger[] {low[0].Mod(P), low[1].Mod(P)};
            high = new BigInteger[] {high[0].Mod(P), high[1].Mod(P)};
        }
        if (low[1].SignValue == 0) {
            return BigInteger.Zero;
        }
        return low[0].Multiply(low[1].Mod(P).ModInverse(P)).Mod(P);
    }

    internal static BigInteger LadderScalar(byte[] random) {
        return Bytes.Le(random, 0, 20).Xor(SCALAR_MASK);
    }
}
