using System.Text;

namespace S7CommPlus.V1SessionKey;

/// <summary>The public-key family of a V1 SessionKey PLC: the first byte of its fingerprint.</summary>
internal sealed class KeyFamily {
    public static readonly KeyFamily S7_1500 = new(0, 40, 180, 1, 16, 60, "S7_1500");
    public static readonly KeyFamily S7_1200 = new(1, 40, 180, 0x101, 0x110, 60, "S7_1200");
    public static readonly KeyFamily PLCSIM = new(3, 64, 216, 0x301, 0x310, 96, "PLCSIM");

    private static readonly KeyFamily[] ALL = {S7_1500, S7_1200, PLCSIM};

    public readonly int id;
    internal readonly int publicKeyLength;
    internal readonly int blobLength;
    internal readonly int symmetricKeyFlags;
    internal readonly int publicKeyFlags;
    internal readonly int encryptedSeedLength;
    private readonly string name;

    private KeyFamily(int id, int publicKeyLength, int blobLength, int symmetricKeyFlags, int publicKeyFlags, int encryptedSeedLength,
            string name) {
        this.id = id;
        this.publicKeyLength = publicKeyLength;
        this.blobLength = blobLength;
        this.symmetricKeyFlags = symmetricKeyFlags;
        this.publicKeyFlags = publicKeyFlags;
        this.encryptedSeedLength = encryptedSeedLength;
        this.name = name;
    }

    /// <summary>The family's id: the first byte of a key fingerprint.</summary>
    public int Id => id;

    /// <summary>The symmetric-key flags of the legitimation blob: 1 for real PLCs.</summary>
    internal int SymmetricKeyFlagsLegitimation() {
        return this == PLCSIM ? symmetricKeyFlags : 1;
    }

    internal int PublicKeyFlags() {
        return publicKeyFlags;
    }

    internal int SymmetricKeyFlags() {
        return symmetricKeyFlags;
    }

    public static KeyFamily Of(int id) {
        foreach (KeyFamily family in ALL) {
            if (family.id == id) {
                return family;
            }
        }
        throw new ArgumentException(J.Format("Unsupported public-key family 0x%02X", id));
    }

    public override string ToString() => name;
}
