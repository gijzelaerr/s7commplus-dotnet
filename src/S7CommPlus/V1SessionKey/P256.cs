using BigInteger = Org.BouncyCastle.Math.BigInteger;
using System.Text;

namespace S7CommPlus.V1SessionKey;


/// <summary>
/// Point multiplication on NIST P-256 in affine coordinates, for the PLCSIM seed's ECDH with a
/// caller-chosen ephemeral scalar. Not constant-time: the scalar is ephemeral and used once.
/// </summary>
static class P256 {
    internal static readonly BigInteger P = new BigInteger("ffffffff00000001000000000000000000000000ffffffffffffffffffffffff", 16);
    internal static readonly BigInteger A = P.Subtract(BigInteger.ValueOf(3));
    internal static readonly BigInteger B = new BigInteger("5ac635d8aa3a93e7b3ebbd55769886bc651d06b0cc53b0f63bce3c3e27d2604b", 16);
    internal static readonly BigInteger N = new BigInteger("ffffffff00000000ffffffffffffffffbce6faada7179e84f3b9cac2fc632551", 16);
    internal static readonly BigInteger[] G = {
        new BigInteger("6b17d1f2e12c4247f8bce6e563a440f277037d812deb33a0f4a13945d898c296", 16),
        new BigInteger("4fe342e2fe1a7f9b8ee7eb4a7c0f9e162bce33576b315ececbb6406837bf51f5", 16)
    };


    internal static bool OnCurve(BigInteger[] point) {
        BigInteger x = point[0];
        BigInteger y = point[1];
        return y.Multiply(y).Subtract(x.Pow(3).Add(A.Multiply(x)).Add(B)).Mod(P).SignValue == 0;
    }

    private static BigInteger[] Add(BigInteger[] p, BigInteger[] q) {
        if (p == null) {
            return q;
        }
        if (q == null) {
            return p;
        }
        BigInteger lambda;
        if (p[0].Equals(q[0])) {
            if (p[1].Add(q[1]).Mod(P).SignValue == 0) {
                return null;
            }
            lambda = BigInteger.ValueOf(3).Multiply(p[0].Pow(2)).Add(A).Multiply(p[1].ShiftLeft(1).Mod(P).ModInverse(P)).Mod(P);
        } else {
            lambda = q[1].Subtract(p[1]).Multiply(q[0].Subtract(p[0]).Mod(P).ModInverse(P)).Mod(P);
        }
        BigInteger x = lambda.Pow(2).Subtract(p[0]).Subtract(q[0]).Mod(P);
        BigInteger y = lambda.Multiply(p[0].Subtract(x)).Subtract(p[1]).Mod(P);
        return new BigInteger[] {x, y};
    }

    internal static BigInteger[] Multiply(BigInteger scalar, BigInteger[] point) {
        BigInteger[] result = null;
        for (int bit = scalar.BitLength - 1; bit >= 0; bit--) {
            result = Add(result, result);
            if (scalar.TestBit(bit)) {
                result = Add(result, point);
            }
        }
        return result;
    }
}
