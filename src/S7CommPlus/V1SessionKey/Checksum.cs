using BigInteger = Org.BouncyCastle.Math.BigInteger;
using System.Text;

namespace S7CommPlus.V1SessionKey;


/// <summary>The blob checksum's multiplication in GF(2^128) (s7commplus <c>real_plc/checksum.py</c>).</summary>
static class Checksum {
    private static readonly BigInteger POLYNOMIAL = BigInteger.One.ShiftLeft(128).Or(BigInteger.One.ShiftLeft(32))
            .Or(BigInteger.One.ShiftLeft(15)).Or(BigInteger.ValueOf(4)).Or(BigInteger.One);


    internal static BigInteger Multiply(BigInteger a, BigInteger b) {
        BigInteger product = BigInteger.Zero;
        while (b.SignValue != 0) {
            if (b.TestBit(0)) {
                product = product.Xor(a);
            }
            b = b.ShiftRight(1);
            a = a.ShiftLeft(1);
            if (a.TestBit(128)) {
                a = a.Xor(POLYNOMIAL);
            }
        }
        return product;
    }
}
