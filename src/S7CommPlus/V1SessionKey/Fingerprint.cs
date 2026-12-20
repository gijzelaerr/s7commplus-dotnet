using System.Text;

namespace S7CommPlus.V1SessionKey;

/// <summary>
/// The 8-byte challenge fingerprint that the session key derivation mixes in (s7commplus
/// <c>real_plc/fingerprint.py</c>; the tables are recovered from HarpoS7's Family 0 code).
/// </summary>
static class Fingerprint {
    internal const int LENGTH = 8;

    internal static readonly byte[] INV_SBOX = Bytes.Of("52096ad53036a538bf40a39e81f3d7fb7ce339829b2fff87348e4344c4dee9cb547b9432a6c2233dee4c950b42fac34e082ea16628d924b2765ba2496d8bd12572f8f66486689816d4a45ccc5d65b6926c704850fdedb9da5e154657a78d9d8490d8ab008cbcd30af7e45805b8b34506d02c1e8fca3f0f02c1afbd0301138a6b3a9111414f67dcea97f2cfcef0b4e67396ac7422e7ad3585e2f937e81c75df6e47f11a711d29c5896fb7620eaa18be1bfc563e4bc6d279209adbc0fe78cd5af41fdda8338807c731b11210592780ec5f60517fa919b54a0d2de57a9f93c99cefa0e03b4dae2af5b0c8ebbb3c83539961172b047eba77d626e169146355210c7d");
    internal static readonly byte[] INPUT_KEY = Bytes.Of("84bf37e056af421191579ebc641c9fb3");
    internal static readonly byte[][] ROUND_KEYS = {Bytes.Of("3be4b25d87bcc3db"), Bytes.Of("ad4c460f7324d5cf"), Bytes.Of("643ee25f3892b80e"), Bytes.Of("d352fe09ba330dea"), Bytes.Of("2525c6a827cee55b"), Bytes.Of("71f7c262b60c0900"), Bytes.Of("54f7229eba99cbc6"), Bytes.Of("40a2f2cad7bfe29d"), Bytes.Of("bda945cd3d9beef6"), Bytes.Of("d2a3717b0ee1b5a4"), Bytes.Of("daa465fa78e749e0"), Bytes.Of("7600329783ca7cfe"), Bytes.Of("fe5240529c64dfd6")};
    internal static readonly int[][][] ROUND_WIRING = {
        new[] {new[] {1, 7, 6, 5, 4}, new[] {0, 3, 2, 1, 0}, new[] {0, 7, 6, 5, 4}, new[] {1, 3, 2, 1, 0}, new[] {2, 7, 6, 5, 4}, new[] {2, 3, 2, 1, 0}, new[] {3, 7, 6, 5, 4}, new[] {3, 3, 2, 1, 0}},
        new[] {new[] {2, 2, 1, 0, 3}, new[] {3, 2, 1, 0, 3}, new[] {1, 2, 1, 0, 3}, new[] {0, 2, 1, 0, 3}, new[] {2, 4, 5, 6, 7}, new[] {3, 4, 5, 6, 7}, new[] {1, 4, 5, 6, 7}, new[] {0, 4, 5, 6, 7}},
        new[] {new[] {3, 0, 4, 1, 5}, new[] {2, 0, 4, 1, 5}, new[] {0, 0, 4, 1, 5}, new[] {1, 0, 4, 1, 5}, new[] {3, 3, 7, 2, 6}, new[] {2, 3, 7, 2, 6}, new[] {0, 3, 7, 2, 6}, new[] {1, 3, 7, 2, 6}},
        new[] {new[] {2, 5, 1, 4, 0}, new[] {1, 5, 1, 4, 0}, new[] {0, 5, 1, 4, 0}, new[] {3, 5, 1, 4, 0}, new[] {2, 6, 2, 7, 3}, new[] {3, 6, 2, 7, 3}, new[] {1, 6, 2, 7, 3}, new[] {0, 6, 2, 7, 3}},
        new[] {new[] {3, 4, 0, 5, 3}, new[] {2, 4, 0, 5, 3}, new[] {1, 4, 0, 5, 3}, new[] {0, 4, 0, 5, 3}, new[] {0, 7, 2, 6, 1}, new[] {1, 7, 2, 6, 1}, new[] {3, 7, 2, 6, 1}, new[] {2, 7, 2, 6, 1}},
        new[] {new[] {1, 4, 3, 5, 2}, new[] {3, 4, 3, 5, 2}, new[] {0, 4, 3, 5, 2}, new[] {2, 4, 3, 5, 2}, new[] {2, 7, 1, 6, 0}, new[] {0, 7, 1, 6, 0}, new[] {1, 7, 1, 6, 0}, new[] {3, 7, 1, 6, 0}},
        new[] {new[] {0, 3, 4, 1, 7}, new[] {2, 2, 5, 0, 6}, new[] {3, 2, 5, 0, 6}, new[] {2, 3, 4, 1, 7}, new[] {1, 3, 4, 1, 7}, new[] {3, 3, 4, 1, 7}, new[] {1, 2, 5, 0, 6}, new[] {0, 2, 5, 0, 6}},
        new[] {new[] {3, 1, 3, 2, 5}, new[] {2, 1, 3, 2, 5}, new[] {0, 1, 3, 2, 5}, new[] {2, 7, 0, 6, 4}, new[] {1, 1, 3, 2, 5}, new[] {0, 7, 0, 6, 4}, new[] {1, 7, 0, 6, 4}, new[] {3, 7, 0, 6, 4}},
        new[] {new[] {0, 5, 2, 6, 4}, new[] {1, 3, 1, 7, 0}, new[] {1, 5, 2, 6, 4}, new[] {3, 3, 1, 7, 0}, new[] {2, 5, 2, 6, 4}, new[] {2, 3, 1, 7, 0}, new[] {3, 5, 2, 6, 4}, new[] {0, 3, 1, 7, 0}},
        new[] {new[] {2, 0, 7, 2, 1}, new[] {0, 4, 5, 6, 3}, new[] {3, 0, 7, 2, 1}, new[] {1, 4, 5, 6, 3}, new[] {3, 4, 5, 6, 3}, new[] {1, 0, 7, 2, 1}, new[] {2, 4, 5, 6, 3}, new[] {0, 0, 7, 2, 1}},
        new[] {new[] {2, 0, 6, 2, 4}, new[] {3, 0, 6, 2, 4}, new[] {0, 0, 6, 2, 4}, new[] {3, 7, 1, 5, 3}, new[] {2, 7, 1, 5, 3}, new[] {1, 7, 1, 5, 3}, new[] {1, 0, 6, 2, 4}, new[] {0, 7, 1, 5, 3}},
        new[] {new[] {3, 4, 0, 3, 1}, new[] {0, 4, 0, 3, 1}, new[] {2, 4, 0, 3, 1}, new[] {1, 7, 2, 5, 6}, new[] {2, 7, 2, 5, 6}, new[] {0, 7, 2, 5, 6}, new[] {3, 7, 2, 5, 6}, new[] {1, 4, 0, 3, 1}},
        new[] {new[] {3, 4, 2, 6, 0}, new[] {1, 4, 2, 6, 0}, new[] {2, 5, 1, 3, 7}, new[] {2, 4, 2, 6, 0}, new[] {0, 4, 2, 6, 0}, new[] {1, 5, 1, 3, 7}, new[] {3, 5, 1, 3, 7}, new[] {0, 5, 1, 3, 7}}};
    internal static readonly int[][] OUTPUT_CRUMBS = {new[] {3, 0, 6}, new[] {3, 3, 2}, new[] {3, 1, 5}, new[] {3, 4, 7}, new[] {2, 0, 6}, new[] {2, 3, 2}, new[] {2, 1, 5}, new[] {2, 4, 7}, new[] {1, 0, 6}, new[] {1, 3, 2}, new[] {1, 1, 5}, new[] {1, 4, 7}, new[] {0, 0, 6}, new[] {0, 3, 2}, new[] {0, 1, 5}, new[] {0, 4, 7}};
    internal static readonly byte[][] OUTPUT_ENCODING = {Bytes.Of("03090f0c060a040701000b0e0d020805"),
        Bytes.Of("0d030e0008060109020c0b0407050f0a"),
        Bytes.Of("040801030e0b000705020d0f0a090c06"),
        Bytes.Of("080f050a0c070201090d0400060e030b"),
        Bytes.Of("01060d090f030e040a0b02050c080700"),
        Bytes.Of("0608070c0103090a0f0005020d0b0e04"),
        Bytes.Of("050c0b020a0d07030608000e04090f01"),
        Bytes.Of("0d090a04020f0108070b06050e00030c"),
        Bytes.Of("010c030e09020d0508070b0f0a040006"),
        Bytes.Of("0201080b0d0407000a030c0f0e060509"),
        Bytes.Of("01040a0f060d0b0e0907000c05080302"),
        Bytes.Of("020008050f0d0e09010c0a0307060b04"),
        Bytes.Of("0f020d050a080906010b0e030c070004"),
        Bytes.Of("0801040e000603050d090c0f070a0b02"),
        Bytes.Of("030e0c040701050b020608000f0a0d09"),
        Bytes.Of("0e08070d0904060c020a050b00030f01")};
    /// <summary><c>_CRUMB_AT[j][k][v]</c>: two bits of <c>v</c> (bit j and bit j+4) moved to bits 2k and 2k+1.</summary>
    private static readonly int[][][] CRUMB_AT = J.NewArray<int>(4, 4, 256);

    static Fingerprint() {
        for (int j = 0; j < 4; j++) {
            for (int k = 0; k < 4; k++) {
                for (int v = 0; v < 256; v++) {
                    int crumb = ((v >> j) & 1) | (((v >> (j + 4)) & 1) << 1);
                    CRUMB_AT[j][k][v] = (crumb << (2 * k)) & 0xff;
                }
            }
        }
    }


    internal static byte[] Of(byte[] challenge) {
        if (challenge.Length < 18) {
            throw new ArgumentException("challenge must be at least 18 bytes");
        }
        int[] y = new int[16];
        for (int i = 0; i < 16; i++) {
            y[i] = INV_SBOX[(challenge[2 + i] ^ INPUT_KEY[i]) & 0xff] & 0xff;
        }
        int[] state = new int[8];
        for (int i = 0; i < 8; i++) {
            state[i] = y[i] ^ y[i + 8];
        }
        for (int round = 0; round < ROUND_KEYS.Length; round++) {
            int[] next = new int[8];
            for (int i = 0; i < 8; i++) {
                int[] w = ROUND_WIRING[round][i];
                int[][] c = CRUMB_AT[w[0]];
                int mixed = c[0][state[w[1]]] | c[1][state[w[2]]] | c[2][state[w[3]]] | c[3][state[w[4]]];
                next[i] = INV_SBOX[(mixed ^ ROUND_KEYS[round][i]) & 0xff] & 0xff;
            }
            state = next;
        }
        byte[] output = new byte[LENGTH];
        for (int index = 0; index < LENGTH; index++) {
            int high = Output(state, 2 * index);
            int low = Output(state, 2 * index + 1);
            output[index] = (byte) ((high << 4) | low);
        }
        return output;
    }

    private static int Output(int[] state, int n) {
        int[] crumbs = OUTPUT_CRUMBS[n];
        int[][] c = CRUMB_AT[crumbs[0]];
        return OUTPUT_ENCODING[n][c[0][state[crumbs[1]]] | c[1][state[crumbs[2]]]] & 0xff;
    }
}
