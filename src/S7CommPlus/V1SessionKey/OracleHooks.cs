using BigInteger = Org.BouncyCastle.Math.BigInteger;
using System.Text;

namespace S7CommPlus.V1SessionKey;


/// <summary>
/// The PLCSIM primitives with their random draws given, for the conformance decoder oracle. Not
/// part of the API.
/// </summary>
internal static class OracleHooks {

    /// <summary>AES-GCM with a 24-byte tag state as PLCSIM uses it: the ciphertext and the 16-byte tag.</summary>
    public static byte[][] Gcm24(byte[] key, byte[] iv, byte[] plaintext) {
        AesGcm24 gcm = new AesGcm24(key);
        gcm.Start(iv);
        byte[] isSealed = gcm.Encrypt(plaintext);
        return new byte[][] {isSealed, gcm.Tag()};
    }

    private static bool ValidScalar(byte[] scalar) {
        BigInteger value = new BigInteger(1, scalar);
        return value.SignValue > 0 && value.CompareTo(P256.N) < 0;
    }

    /// <summary>A source that hands out the given draws in order.</summary>
    private static Bytes.RandomSource Draws(params byte[][] values) {
        return new DrawSource(values);
    }

    private sealed class DrawSource : Bytes.RandomSource {
        private readonly byte[][] values;
        private int next;

        public DrawSource(byte[][] values) {
            this.values = values;
        }

        public byte[] Next(int length) {
            byte[] value = values[next++];
            if (value.Length != length) {
                throw new InvalidOperationException("draw of " + length + " bytes, have " + value.Length);
            }
            return value;
        }
    }

    /// <summary>The PLCSIM SessionKey blob and the session key, or null for a scalar outside the group.</summary>
    public static byte[][] PlcsimBlob(byte[] challenge, byte[] publicKey, byte[] key1, byte[] key2, byte[] iv, byte[] scalar) {
        if (!ValidScalar(scalar)) {
            return null;
        }
        return Plcsim.Authenticate(challenge, publicKey, key1, key2, iv, new BigInteger(1, scalar));
    }

    /// <summary>The PLCSIM password legitimation blob, or null for a scalar outside the group.</summary>
    public static byte[] PlcsimLegitimation(byte[] challenge, byte[] publicKey, byte[] sessionKey, string password, byte[] iv,
            byte[] scalar) {
        if (!ValidScalar(scalar)) {
            return null;
        }
        return V1Legitimation.Plcsim(challenge, publicKey, sessionKey, password, Draws(J.CopyOf(scalar, 32), iv));
    }
}
