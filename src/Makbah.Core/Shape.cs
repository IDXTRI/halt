namespace Makbah;

public enum Kind { Empty, Text, Jpeg, Png, Gif, Zip, Pdf, Gzip, SevenZip, Rar, Exe, GitPack, Zlib, Bmp, Office, Sqlite, Media, Other }

/// <summary>
/// What a file looks like from the outside: its type, whether its ending is right for that type,
/// and whether a few blocks of it look like random noise. Locked (encrypted) data looks like pure noise.
/// </summary>
public sealed record Shape(Kind Kind, bool EndingOk, byte NoisyBlocks, byte Blocks, long Size)
{
    const int Block = 4096;

    public static Shape Read(FileStream f)
    {
        long size = f.Length;
        if (size == 0) return new(Kind.Empty, true, 0, 0, 0);
        var head = Part(f, 0, size);
        var kind = KindOf(head);
        byte noisy = 0, blocks = 0;
        // Start, one third, two thirds, end. Small files have fewer separate blocks.
        long last = Math.Max(0, size - Block);
        long[] at = size <= Block ? [0] : size <= 4 * Block ? [0, last] : [0, last / 3, last * 2 / 3, last];
        byte[] tail = head;
        for (int i = 0; i < at.Length; i++)
        {
            var b = i == 0 ? head : tail = Part(f, at[i], size);
            bool noise = LooksRandom(b);
            if (kind == Kind.Jpeg) noise &= i > 0 && BrokenJpegData(b);
            if (noise) noisy |= (byte)(1 << i);
            blocks++;
        }
        return new(kind, EndingFits(kind, tail), noisy, blocks, size);
    }

    static byte[] Part(FileStream f, long at, long size)
    {
        var b = new byte[Math.Min(Block, size - at)];
        f.Position = at;
        int n = f.ReadAtLeast(b, b.Length, false);
        return n == b.Length ? b : b[..n];
    }

    /// <summary>
    /// Did a healthy file turn into a locked one? Needs both a loss (type, readable part or ending) and noise.
    /// <paramref name="finished"/> means nobody is still writing, so the ending can be trusted.
    /// </summary>
    public bool TurnedInto(Shape now, bool finished)
    {
        if (now.Size == 0 || Kind == Kind.Empty) return false;
        bool knownNow = now.Kind is not (Kind.Other or Kind.Text);
        if (Kind != Kind.Other && now.Kind == Kind.Other && ((now.NoisyBlocks & 1) != 0 || (Kind == Kind.Text && Size < 256))) return true;
        // These types never contain pure noise. Archives and PDFs do, so noise inside them proves nothing.
        if (now.Kind == Kind && Kind is Kind.Text or Kind.Bmp or Kind.Jpeg && (now.NoisyBlocks & ~NoisyBlocks) != 0) return true;
        if (Kind == Kind.Other && !knownNow && NoisyBlocks == 0 && (now.NoisyBlocks & 1) != 0) return true;
        return finished && now.Kind == Kind && EndingOk && !now.EndingOk && knownNow;
    }

    /// <summary>A new file that is only noise and has no known type, like a locked copy.</summary>
    public bool IsNoise => Kind == Kind.Other && (NoisyBlocks & 1) != 0;

    /// <summary>
    /// Chi-squared test: counts how evenly the 256 byte values are spread. Random data lands near 255.
    /// Compressed pictures and archives usually land clearly higher; text lands far higher.
    /// </summary>
    public static bool LooksRandom(ReadOnlySpan<byte> b)
    {
        if (b.Length < 256) return false;
        Span<int> count = stackalloc int[256];
        foreach (byte x in b) count[x]++;
        double expect = b.Length / 256.0, chi = 0;
        foreach (int c in count) chi += (c - expect) * (c - expect) / expect;
        return chi < 360;
    }

    /// <summary>
    /// Inside JPEG picture data a 0xFF byte is always escaped or starts a marker. Noise breaks that rule at once.
    /// </summary>
    static bool BrokenJpegData(ReadOnlySpan<byte> b)
    {
        int broken = 0;
        for (int i = 0; i + 1 < b.Length; i++)
            if (b[i] == 0xFF && b[i + 1] is not (0x00 or 0xFF or (>= 0xC0 and <= 0xFE))) broken++;
        return broken >= 4;
    }

    static Kind KindOf(ReadOnlySpan<byte> b)
    {
        if (b.StartsWith<byte>([0xFF, 0xD8, 0xFF])) return Kind.Jpeg;
        if (b.StartsWith<byte>([0x89, (byte)'P', (byte)'N', (byte)'G'])) return Kind.Png;
        if (b.StartsWith("GIF8"u8)) return Kind.Gif;
        if (b.StartsWith("PK\x03\x04"u8) || b.StartsWith("PK\x05\x06"u8)) return Kind.Zip;
        if (b.StartsWith("%PDF"u8)) return Kind.Pdf;
        if (b.StartsWith<byte>([0x1F, 0x8B])) return Kind.Gzip;
        if (b.StartsWith<byte>([(byte)'7', (byte)'z', 0xBC, 0xAF])) return Kind.SevenZip;
        if (b.StartsWith("Rar!"u8)) return Kind.Rar;
        if (b.StartsWith("MZ"u8) && b.Length > 64) return Kind.Exe;
        if (b.StartsWith("PACK"u8) || b.StartsWith<byte>([0xFF, (byte)'t', (byte)'O', (byte)'c'])) return Kind.GitPack;
        if (b.StartsWith("BM"u8) && b.Length > 54 && b[10] >= 54) return Kind.Bmp;
        if (b.StartsWith<byte>([0xD0, 0xCF, 0x11, 0xE0])) return Kind.Office;
        if (b.StartsWith("SQLite format 3"u8)) return Kind.Sqlite;
        if (b.StartsWith("ID3"u8) || b.StartsWith("RIFF"u8) || b.StartsWith("OggS"u8) || b.StartsWith("fLaC"u8) || (b.Length > 8 && b[4..8].SequenceEqual("ftyp"u8))) return Kind.Media;
        if (IsText(b)) return Kind.Text;
        // Two-byte zlib header (used by git objects). One random file in about 1,000 matches by luck.
        if (b.Length > 2 && b[0] == 0x78 && b[1] is 0x01 or 0x5E or 0x9C or 0xDA && (b[0] * 256 + b[1]) % 31 == 0) return Kind.Zlib;
        return Kind.Other;
    }

    static bool IsText(ReadOnlySpan<byte> b)
    {
        if (b.StartsWith<byte>([0xFF, 0xFE]) || b.StartsWith<byte>([0xFE, 0xFF])) return !LooksRandom(b); // UTF-16
        int odd = 0;
        foreach (byte x in b) if (x == 0 || (x < 32 && x is not (9 or 10 or 12 or 13 or 27))) odd++;
        if (odd * 50 > b.Length) return false;
        // Bytes above 127 must form valid UTF-8, except for a character cut off at the block edge.
        int bad = 0;
        for (var rest = b; rest.Length > 0;)
        {
            var st = System.Text.Rune.DecodeFromUtf8(rest, out _, out int used);
            if (st == System.Buffers.OperationStatus.InvalidData) bad++;
            rest = rest[Math.Max(1, used)..];
        }
        return bad * 20 <= b.Length;
    }

    static bool EndingFits(Kind k, ReadOnlySpan<byte> tail) => k switch
    {
        Kind.Jpeg => tail.LastIndexOf<byte>([0xFF, 0xD9]) >= 0,
        Kind.Png => tail.IndexOf("IEND"u8) >= 0,
        Kind.Zip => tail.IndexOf("PK\x05\x06"u8) >= 0,
        Kind.Pdf => tail.IndexOf("%%EOF"u8) >= 0,
        _ => true,
    };
}
