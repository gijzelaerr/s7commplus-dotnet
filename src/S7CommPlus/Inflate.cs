namespace S7CommPlus;

/// <summary>
/// A raw DEFLATE (RFC 1951) decoder in the style of Mark Adler's puff.c, with zlib's acceptance rules where
/// they differ, ported from s7commplus-lean's Inflate module (through s7commplus-go). s7commplus reads
/// preset-dictionary streams with <c>zlib.decompressobj(wbits=-15, zdict=...)</c>; .NET's inflater takes no
/// preset dictionary, so this decoder decides those streams:
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>a Huffman code may be incomplete only when it is a single code of length 1, or empty; an
/// over-subscribed code is refused;</item>
/// <item>a symbol of an incomplete code that has no code is refused after the bits zlib reads for it; an
/// empty code-length code reads every symbol as a zero length;</item>
/// <item>the literal/length code must give symbol 256 a length; more than 286 literal/length or 30 distance
/// codes are refused; symbols 286, 287, 30 and 31 are refused;</item>
/// <item>a distance may reach into the dictionary but not before it.</item>
/// </list>
/// </remarks>
internal static class Inflate
{
    /// <summary>The input ended before the final block.</summary>
    internal sealed class TruncatedException : Exception
    {
    }

    /// <summary>The stream is not valid DEFLATE.</summary>
    internal sealed class InvalidException : Exception
    {
        public InvalidException(string message) : base(message)
        {
        }
    }

    private sealed class BitReader
    {
        private readonly byte[] _data;
        private readonly int _start;
        private readonly int _end;
        public long Pos;

        public BitReader(byte[] data, int start, int end)
        {
            _data = data;
            _start = start;
            _end = end;
        }

        public int Bit()
        {
            long at = _start + Pos / 8;
            if (at >= _end)
            {
                throw new TruncatedException();
            }
            int v = (_data[at] >> (int)(Pos % 8)) & 1;
            Pos++;
            return v;
        }

        public int Read(int n)
        {
            int v = 0;
            for (int i = 0; i < n; i++)
            {
                v |= Bit() << i;
            }
            return v;
        }

        /// <summary>The byte offset after the current bit, rounded up, relative to the start.</summary>
        public int AlignedByte => (int)((Pos + 7) / 8);

        public int Length => _end - _start;

        public byte ByteAt(int index) => _data[_start + index];
    }

    private sealed class Huffman
    {
        public readonly int[] Counts = new int[16];
        public readonly List<int> Symbols = new();

        /// <summary>The canonical code of the given lengths, or null when it is over-subscribed, or incomplete and not allowed to be.</summary>
        public static Huffman? Build(IReadOnlyList<int> lengths, bool codeLengths)
        {
            var h = new Huffman();
            foreach (int l in lengths)
            {
                if (l < 16)
                {
                    h.Counts[l]++;
                }
            }
            int maxLen = 0;
            for (int l = 1; l < 16; l++)
            {
                if (h.Counts[l] > 0)
                {
                    maxLen = l;
                }
            }
            int left = 1;
            for (int l = 1; l < 16; l++)
            {
                left = 2 * left - h.Counts[l];
                if (left < 0)
                {
                    return null;
                }
            }
            if (maxLen > 0 && left > 0 && (codeLengths || maxLen != 1))
            {
                return null;
            }
            for (int l = 1; l < 16; l++)
            {
                for (int s = 0; s < lengths.Count; s++)
                {
                    if (lengths[s] == l)
                    {
                        h.Symbols.Add(s);
                    }
                }
            }
            h.Counts[0] = 0;
            return h;
        }

        public int Decode(BitReader b)
        {
            int code = 0, first = 0, index = 0;
            for (int l = 1; l < 16; l++)
            {
                code |= b.Bit();
                int count = Counts[l];
                if (code < first + count)
                {
                    return Symbols[index + code - first];
                }
                int longer = 0;
                for (int m = l + 1; m < 16; m++)
                {
                    longer += Counts[m];
                }
                if (longer == 0)
                {
                    break;
                }
                index += count;
                first = (first + count) << 1;
                code <<= 1;
            }
            throw new InvalidException("invalid code");
        }
    }

    private static readonly int[] LengthBase =
        { 3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258 };
    private static readonly int[] LengthExtra =
        { 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0 };
    private static readonly int[] DistBase =
    {
        1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537,
        2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577,
    };
    private static readonly int[] DistExtra =
        { 0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13 };
    private static readonly int[] CodeLengthOrder = { 16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15 };

    private static (Huffman Lit, Huffman Dist) FixedCodes()
    {
        int[] lengths = new int[288];
        for (int i = 0; i < lengths.Length; i++)
        {
            lengths[i] = i < 144 ? 8 : i < 256 ? 9 : i < 280 ? 7 : 8;
        }
        int[] dists = Enumerable.Repeat(5, 32).ToArray();
        return (Huffman.Build(lengths, false)!, Huffman.Build(dists, false)!);
    }

    private static void Codes(Huffman lit, Huffman dist, BitReader b, List<byte> history, int limit)
    {
        while (true)
        {
            if (history.Count > limit)
            {
                throw new InvalidException("too much output");
            }
            int sym = lit.Decode(b);
            if (sym < 256)
            {
                history.Add((byte)sym);
                continue;
            }
            if (sym == 256)
            {
                return;
            }
            int i = sym - 257;
            if (i >= 29)
            {
                throw new InvalidException("invalid literal/length code");
            }
            int length = LengthBase[i] + b.Read(LengthExtra[i]);
            int dsym = dist.Decode(b);
            if (dsym >= 30)
            {
                throw new InvalidException("invalid distance code");
            }
            int distance = DistBase[dsym] + b.Read(DistExtra[dsym]);
            if (distance > history.Count)
            {
                throw new InvalidException("invalid distance too far back");
            }
            for (int k = 0; k < length; k++)
            {
                history.Add(history[history.Count - distance]);
            }
        }
    }

    private static List<int> ReadCodeLengths(Huffman? clen, int count, BitReader b)
    {
        var lengths = new List<int>(count);
        while (lengths.Count < count)
        {
            int sym = 0;
            if (clen != null)
            {
                sym = clen.Decode(b);
            }
            else
            {
                b.Bit();
            }
            if (sym < 16)
            {
                lengths.Add(sym);
                continue;
            }
            int value = 0, repeatBits = 7, repeatBase = 11;
            if (sym == 16)
            {
                if (lengths.Count == 0)
                {
                    throw new InvalidException("invalid bit length repeat");
                }
                value = lengths[^1];
                repeatBits = 2;
                repeatBase = 3;
            }
            else if (sym == 17)
            {
                repeatBits = 3;
                repeatBase = 3;
            }
            int n = repeatBase + b.Read(repeatBits);
            if (lengths.Count + n > count)
            {
                throw new InvalidException("invalid bit length repeat");
            }
            for (int k = 0; k < n; k++)
            {
                lengths.Add(value);
            }
        }
        return lengths;
    }

    private static (Huffman Lit, Huffman Dist) DynamicCodes(BitReader b)
    {
        int nlen = b.Read(5) + 257;
        int ndist = b.Read(5) + 1;
        int ncode = b.Read(4) + 4;
        if (nlen > 286 || ndist > 30)
        {
            throw new InvalidException("too many length or distance symbols");
        }
        int[] clens = new int[19];
        bool empty = true;
        for (int i = 0; i < ncode; i++)
        {
            int l = b.Read(3);
            clens[CodeLengthOrder[i]] = l;
            if (l != 0)
            {
                empty = false;
            }
        }
        Huffman? clen = null;
        if (!empty)
        {
            clen = Huffman.Build(clens, true) ?? throw new InvalidException("invalid code lengths set");
        }
        List<int> lengths = ReadCodeLengths(clen, nlen + ndist, b);
        if (lengths[256] == 0)
        {
            throw new InvalidException("invalid code -- missing end-of-block");
        }
        Huffman lit = Huffman.Build(lengths.GetRange(0, nlen), false) ?? throw new InvalidException("invalid literal/lengths set");
        Huffman dist = Huffman.Build(lengths.GetRange(nlen, ndist), false) ?? throw new InvalidException("invalid distances set");
        return (lit, dist);
    }

    private static void Stored(BitReader b, List<byte> history)
    {
        int at = b.AlignedByte;
        if (at + 4 > b.Length)
        {
            throw new TruncatedException();
        }
        int n = b.ByteAt(at) | b.ByteAt(at + 1) << 8;
        int complement = b.ByteAt(at + 2) | b.ByteAt(at + 3) << 8;
        if (n + complement != 0xffff)
        {
            throw new InvalidException("invalid stored block lengths");
        }
        if (at + 4 + n > b.Length)
        {
            for (int i = at + 4; i < b.Length; i++) // for OpenEnded
            {
                history.Add(b.ByteAt(i));
            }
            throw new TruncatedException();
        }
        for (int i = 0; i < n; i++)
        {
            history.Add(b.ByteAt(at + 4 + i));
        }
        b.Pos = 8L * (at + 4 + n);
    }

    /// <summary>
    /// Inflates the raw DEFLATE stream in <c>data[start, end)</c> after <paramref name="dictionary"/>.
    /// Returns the output and the number of input bytes the stream took, or throws
    /// <see cref="TruncatedException"/> when the input ends before the final block (zlib's
    /// <c>decompressobj</c> answers that with the output so far and no error) and
    /// <see cref="InvalidException"/> for an invalid stream.
    /// </summary>
    public static (byte[] Output, int Consumed) Raw(byte[] data, int start, int end, byte[] dictionary)
    {
        var history = new List<byte>(dictionary);
        int consumed = Raw(new BitReader(data, start, end), history, int.MaxValue);
        return (history.GetRange(dictionary.Length, history.Count - dictionary.Length).ToArray(), consumed);
    }

    /// <summary>Appends what the stream holds to <paramref name="history"/>, which keeps the output so far when it throws.</summary>
    private static int Raw(BitReader b, List<byte> history, int limit)
    {
        while (true)
        {
            int last = b.Bit();
            switch (b.Read(2))
            {
                case 0:
                    Stored(b, history);
                    break;
                case 1:
                {
                    var (lit, dist) = FixedCodes();
                    Codes(lit, dist, b, history, limit);
                    break;
                }
                case 2:
                {
                    var (lit, dist) = DynamicCodes(b);
                    Codes(lit, dist, b, history, limit);
                    break;
                }
                default:
                    throw new InvalidException("invalid block type");
            }
            if (last == 1)
            {
                return b.AlignedByte;
            }
        }
    }

    /// <summary>
    /// Inflates a zlib stream (RFC 1950, no preset dictionary) that may end early, before its last block or its
    /// checksum; a checksum that is there must match. Refuses more output than <paramref name="limit"/>.
    /// </summary>
    public static byte[] OpenEnded(byte[] data, int limit)
    {
        CheckHeader(data, 0);
        var history = new List<byte>();
        int trailer;
        try
        {
            trailer = 2 + Raw(new BitReader(data, 2, data.Length), history, limit);
        }
        catch (TruncatedException)
        {
            return history.ToArray();
        }
        byte[] output = history.ToArray();
        if (trailer + 4 <= data.Length)
        {
            CheckTrailer(data, trailer, output);
        }
        return output;
    }

    /// <summary>The Adler-32 checksum of <c>data[offset, offset + length)</c>.</summary>
    public static long Adler32(byte[] data, int offset, int length)
    {
        long a = 1, b = 0;
        for (int i = 0; i < length; i++)
        {
            a = (a + data[offset + i]) % 65521;
            b = (b + a) % 65521;
        }
        return b << 16 | a;
    }

    private static void CheckHeader(byte[] data, int start)
    {
        if (data.Length - start < 2)
        {
            throw new TruncatedException();
        }
        int cmf = data[start], flg = data[start + 1];
        if ((cmf & 0x0f) != 8 || (cmf >> 4) > 7 || (cmf << 8 | flg) % 31 != 0)
        {
            throw new InvalidException("incorrect header check");
        }
        if ((flg & 0x20) != 0)
        {
            throw new InvalidException("stream needs a dictionary");
        }
    }

    private static void CheckTrailer(byte[] data, int trailer, byte[] output)
    {
        long expected = (long)data[trailer] << 24 | (long)data[trailer + 1] << 16 | (long)data[trailer + 2] << 8 | data[trailer + 3];
        if (Adler32(output, 0, output.Length) != expected)
        {
            throw new InvalidException("incorrect data check");
        }
    }

    /// <summary>
    /// Inflates the zlib stream (RFC 1950, no preset dictionary) at <paramref name="start"/>: the header is checked,
    /// and the Adler-32 trailer must be present and match.
    /// </summary>
    public static byte[] Zlib(byte[] data, int start)
    {
        CheckHeader(data, start);
        var (output, consumed) = Raw(data, start + 2, data.Length, Array.Empty<byte>());
        int trailer = start + 2 + consumed;
        if (trailer + 4 > data.Length)
        {
            throw new TruncatedException();
        }
        CheckTrailer(data, trailer, output);
        return output;
    }
}
