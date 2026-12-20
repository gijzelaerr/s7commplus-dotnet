using BigInteger = Org.BouncyCastle.Math.BigInteger;
using System.Text;

namespace S7CommPlus.V1SessionKey;


/// <summary>byte, integer and hash helpers of the SessionKey code.</summary>
static class Bytes {

    internal static byte[] Of(string hex) {
        byte[] output = new byte[hex.Length / 2];
        for (int i = 0; i < output.Length; i++) {
            output[i] = (byte) J.ParseInt(hex.JSubstring(2 * i, 2 * i + 2), 16);
        }
        return output;
    }

    /// <summary><c>int.from_bytes(data, "little")</c>.</summary>
    internal static BigInteger Le(byte[] data, int from, int to) {
        byte[] big = new byte[to - from + 1];
        for (int i = from; i < to; i++) {
            big[to - i] = data[i];
        }
        return new BigInteger(big);
    }

    internal static BigInteger Le(byte[] data) {
        return Le(data, 0, data.Length);
    }

    /// <summary><c>value.to_bytes(length, "little")</c>, the value non-negative and fitting.</summary>
    internal static byte[] ToLe(BigInteger value, int length) {
        byte[] big = value.ToByteArray();
        byte[] output = new byte[length];
        for (int i = 0; i < length && i < big.Length; i++) {
            output[i] = big[big.Length - 1 - i];
        }
        return output;
    }

    internal static byte[] ToBe(BigInteger value, int length) {
        byte[] le = ToLe(value, length);
        byte[] output = new byte[length];
        for (int i = 0; i < length; i++) {
            output[i] = le[length - 1 - i];
        }
        return output;
    }

    internal static long LeLong(byte[] data, int offset) {
        long value = 0;
        for (int i = 7; i >= 0; i--) {
            value = (value << 8) | data[offset + i];
        }
        return value;
    }

    internal static void PutLeLong(byte[] data, int offset, long value) {
        for (int i = 0; i < 8; i++) {
            data[offset + i] = (byte) (value >>> (8 * i));
        }
    }

    internal static void PutLeInt(byte[] data, int offset, long value) {
        for (int i = 0; i < 4; i++) {
            data[offset + i] = (byte) (value >>> (8 * i));
        }
    }

    internal static BigInteger Unsigned(long value) {
        BigInteger result = BigInteger.ValueOf(value & long.MaxValue);
        return value < 0 ? result.SetBit(63) : result;
    }

    internal static byte[] Concat(params byte[][] parts) {
        int length = 0;
        foreach (byte[] part in parts) {
            length += part.Length;
        }
        byte[] output = new byte[length];
        int offset = 0;
        foreach (byte[] part in parts) {
            Array.Copy(part, 0, output, offset, part.Length);
            offset += part.Length;
        }
        return output;
    }

    internal static byte[] Xor(byte[] a, byte[] b, int length) {
        byte[] output = new byte[length];
        for (int i = 0; i < length; i++) {
            output[i] = (byte) (a[i] ^ b[i]);
        }
        return output;
    }

    internal static byte[] Sha256(params byte[][] parts) {
        using var digest = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach (byte[] part in parts) {
            digest.AppendData(part);
        }
        return digest.GetHashAndReset();
    }

    internal static byte[] Sha1(byte[] data) {
        return System.Security.Cryptography.SHA1.HashData(data);
    }

    internal static byte[] HmacSha256(byte[] key, params byte[][] parts) {
        using var mac = System.Security.Cryptography.IncrementalHash.CreateHMAC(System.Security.Cryptography.HashAlgorithmName.SHA256, key);
        foreach (byte[] part in parts) {
            mac.AppendData(part);
        }
        return mac.GetHashAndReset();
    }

    /// <summary>One AES-128 ECB encryption of a 16-byte block.</summary>
    internal static byte[] AesEcb(byte[] key, byte[] block) {
        using var aes = System.Security.Cryptography.Aes.Create();
        aes.Key = key;
        return aes.EncryptEcb(J.CopyOf(block, 16), System.Security.Cryptography.PaddingMode.None);
    }

    /// <summary>A source of random bytes; tests replace it to reproduce a blob.</summary>
    internal interface RandomSource {
        byte[] Next(int length);
    }

    /// <summary>The operating system's random number generator.</summary>
    internal static readonly RandomSource SECURE = new SecureSource();

    private sealed class SecureSource : RandomSource {
        public byte[] Next(int length) {
            return System.Security.Cryptography.RandomNumberGenerator.GetBytes(length);
        }
    }
}
