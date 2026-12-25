using System.Text;
using Xunit;

namespace S7CommPlus.V1SessionKey;



/// <summary>
/// Known answers from Python s7commplus (<c>integration/sessionkey_vectors.py</c>): the same
/// random bytes give the same blobs, byte for byte.
/// </summary>
public class SessionKeyTest {
    /// <summary>Python's <c>Stream</c>: SHA-256 of the label and a 4-byte counter, concatenated.</summary>
    internal sealed class Stream : Bytes.RandomSource {
        private readonly byte[] label;
        private int counter;

        internal Stream(string label) {
            this.label = label.JGetBytes(Encoding.UTF8);
        }

        public byte[] Next(int length) {
            byte[] output = new byte[0];
            while (output.Length < length) {
                output = Bytes.Concat(output, Bytes.Sha256(label, new byte[] {(byte) (counter >> 24), (byte) (counter >> 16),
                    (byte) (counter >> 8), (byte) counter}));
                counter++;
            }
            return J.CopyOf(output, length);
        }
    }

    /// <summary>Hands out fixed byte strings in order.</summary>
    internal sealed class Fixed : Bytes.RandomSource {
        private readonly byte[][] values;
        private int index;

        internal Fixed(byte[][] values) {
            this.values = values;
        }

        public byte[] Next(int length) {
            byte[] value = values[index++];
            Assert.Equal(length, value.Length);
            return value;
        }
    }

    internal static Bytes.RandomSource IsFixed(params byte[][] values) {
        return new Fixed(values);
    }

    internal static List<Dictionary<string, string>> Vectors() {
        List<Dictionary<string, string>> cases = new();
        foreach (string line in TestSupport.ReadText("sessionkey_vectors.txt").Split('\n')) {
            string trimmed = line.TrimEnd('\r');
            if (trimmed.Trim().Length == 0 || trimmed.StartsWith('#')) {
                continue;
            }
            Dictionary<string, string> fields = new();
            foreach (string field in trimmed.Split(' ')) {
                int eq = field.IndexOf('=');
                fields[field.Substring(0, eq)] = field.Substring(eq + 1);
            }
            cases.Add(fields);
        }
        return cases;
    }

    [Fact]
    public void RealPlcBlobsMatchPython() {
        int count = 0;
        foreach (Dictionary<string, string> c in Vectors()) {
            if (!c["kind"].Equals("real")) {
                continue;
            }
            count++;
            byte[] challenge = Bytes.Of(c["challenge"]);
            Assert.Equal(Bytes.Of(c["fingerprintOut"]), Fingerprint.Of(challenge));
            SessionKey.Handshake handshake = SessionKey.Authenticate(challenge, c["fingerprint"], null,
                    new Stream("auth" + c["label"]));
            Assert.True(c["blob"] == Hex(handshake.Blob), c["fingerprint"]);
            Assert.Equal(c["sessionKey"], Hex(handshake.SessionKey));
            byte[] legit = SessionKey.LegitimationBlob(Bytes.Of(c["legitChallenge"]), handshake.PublicKey, handshake.Family,
                    handshake.SessionKey, "sécret", new Stream(c["legitLabel"]));
            Assert.Equal(c["legitBlob"], Hex(legit));
        }
        Assert.Equal(3, count);
    }

    [Fact]
    public void PlcsimBlobsMatchPython() {
        foreach (Dictionary<string, string> c in Vectors()) {
            if (!c["kind"].Equals("plcsim")) {
                continue;
            }
            byte[] publicKey = PublicKeys.Get(c["fingerprint"]);
            byte[][] result = Plcsim.Authenticate(Bytes.Of(c["challenge"]), publicKey, Bytes.Of(c["key1"]),
                    Bytes.Of(c["key2"]), Bytes.Of(c["iv"]), new Org.BouncyCastle.Math.BigInteger(c["scalar"], 16));
            Assert.Equal(c["blob"], Hex(result[0]));
            Assert.Equal(c["sessionKey"], Hex(result[1]));
            byte[] scalar = Bytes.ToBe(new Org.BouncyCastle.Math.BigInteger(c["legitScalar"], 16), 32);
            byte[] legit = SessionKey.LegitimationBlob(Bytes.Of(c["legitChallenge"]), publicKey, KeyFamily.PLCSIM, result[1],
                    "secret", IsFixed(scalar, Bytes.Of(c["legitIv"])));
            Assert.Equal(c["legitBlob"], Hex(legit));
        }
    }

    [Fact]
    public void Fingerprints() {
        Assert.Equal(13, PublicKeys.FingerprintsFor(KeyFamily.S7_1500).Size());
        Assert.Equal(3, PublicKeys.FingerprintsFor(KeyFamily.S7_1200).Size());
        Assert.Equal(KeyFamily.S7_1200, PublicKeys.Parse("01:bd426b091f08731a").Family);
        Assert.Null(PublicKeys.Get("01:0000000000000000"));
        Assert.ThrowsAny<ArgumentException>(() => PublicKeys.Parse("01-BD426B091F08731A"));
        Assert.ThrowsAny<ArgumentException>(() => PublicKeys.Parse("02:BD426B091F08731A"));
        Assert.Equal(KeyFamily.S7_1500, PublicKeys.ParseFamily("00"));
    }

    /// <summary>Known answers of s7commplus <c>_fragment_hmac._continue_sha256</c>.</summary>
    private static readonly string[][] CONTINUED_SHA256 = {
        new[] {"290a11a975fd3c956331c2cc4e1becd682c611435af44d336d9260d205166b52", "", "192", "bc56b7b644196a7799e8b4f6cb633ce422710877cb97b40e6700be87e96526c8"},
        new[] {"ee8f4d7ea69744e74dce81d69c3601a2b63073ae5707905475a8fead8de2b1a3", "0d141b222930373e454c535a61", "205", "948f7613c39e8397e5657ccc0f1743ec59c23635a383b057db4a6ee3c2043575"},
        new[] {"bd3f456322c9f8610b2572cf7b1b8ea3d16ac180044b57b584aa20564a8006ce", "373e454c535a61686f767d848b9299a0a7aeb5bcc3cad1d8dfe6edf4fb020910171e252c333a41484f565d646b727980878e959ca3aab1", "247", "c239215498b3f5ed6b97623c572d774d2c6b190d578b30848d9c8ac5f194ffa0"},
        new[] {"8ce928d3169719190375d6cff71706c023a08e899cb745c02b4c05ee67bdd76e", "383f464d545b626970777e858c939aa1a8afb6bdc4cbd2d9e0e7eef5fc030a11181f262d343b424950575e656c737a81888f969da4abb2b9", "248", "019c79737d46d118e9db494f45803811231de62adc578a59f7ba40de384f5cbd"},
        new[] {"bacf6a16f231ec2453f5c830e55c1010bc9cecafd85c267e34610f4c6848881d", "40474e555c636a71787f868d949ba2a9b0b7bec5ccd3dae1e8eff6fd040b121920272e353c434a51585f666d747b828990979ea5acb3bac1c8cfd6dde4ebf2f9", "256", "4461b65aa447889c608128dbb0569d88676c58ac5a6c42e306f31fdbd5640c80"},
        new[] {"737a95371409e1cc6b9cea940900213c936f4433e1154d43a28bc472ed43d2e6", "c8cfd6dde4ebf2f900070e151c232a31383f464d545b626970777e858c939aa1a8afb6bdc4cbd2d9e0e7eef5fc030a11181f262d343b424950575e656c737a81888f969da4abb2b9c0c7ced5dce3eaf1f8ff060d141b222930373e454c535a61686f767d848b9299a0a7aeb5bcc3cad1d8dfe6edf4fb020910171e252c333a41484f565d646b727980878e959ca3aab1b8bfc6cdd4dbe2e9f0f7fe050c131a21282f363d444b525960676e757c838a91989fa6adb4bbc2c9d0d7dee5ecf3fa01080f161d242b3239", "392", "f790cf1f32ae9333cc55eb280d00d5bdb4c2a0a8175153fe06e9b75f87a79b03"},
    };

    [Fact]
    public void ContinuedSha256MatchesPython() {
        foreach (string[] row in CONTINUED_SHA256) {
            Assert.Equal(row[3], Hex(FragmentHmac.ContinueSha256(Bytes.Of(row[0]), Bytes.Of(row[1]), J.ParseLong(row[2]))));
        }
    }

    [Fact]
    public void FragmentHmacChains() {
        byte[] key = Bytes.Of("000102030405060708090a0b0c0d0e0f1011121314151617");
        byte[] first = "first".JGetBytes(Encoding.UTF8);
        byte[] second = "second".JGetBytes(Encoding.UTF8);
        // Independent tags, from an S7-1200 only.
        FragmentHmac verifier = new FragmentHmac(key, KeyFamily.S7_1200);
        Assert.Equal(first, verifier.Verify(IsSealed(Bytes.HmacSha256(key, first), first)));
        Assert.Equal(second, verifier.Verify(IsSealed(Bytes.HmacSha256(key, second), second)));
        foreach (KeyFamily family in new[] { KeyFamily.S7_1500, KeyFamily.PLCSIM }) {
            FragmentHmac other = new FragmentHmac(key, family);
            other.Verify(IsSealed(Bytes.HmacSha256(key, first), first));
            Assert.ThrowsAny<FragmentHmac.IntegrityFailure>(() => other.Verify(IsSealed(Bytes.HmacSha256(key, second), second)));
        }
        // Feed-forward: the second tag covers the first tag and the data.
        verifier = new FragmentHmac(key, KeyFamily.PLCSIM);
        byte[] tag = Bytes.HmacSha256(key, first);
        verifier.Verify(IsSealed(tag, first));
        Assert.Equal(second, verifier.Verify(IsSealed(Bytes.HmacSha256(key, tag, second), second)));
        // A wrong tag is refused.
        FragmentHmac strict = new FragmentHmac(key, KeyFamily.S7_1500);
        Assert.ThrowsAny<FragmentHmac.IntegrityFailure>(() => strict.Verify(IsSealed(new byte[32], first)));
    }

    private static byte[] IsSealed(byte[] tag, byte[] data) {
        return Bytes.Concat(new byte[] {32}, tag, data);
    }

    private static string Hex(byte[] data) {
        StringBuilder output = new StringBuilder();
        foreach (byte b in data) {
            output.Append(J.Format("%02x", b));
        }
        return output.ToString();
    }
}
