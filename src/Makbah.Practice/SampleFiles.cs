using System.IO.Compression;
using System.Text;

namespace Makbah.Practice;

/// <summary>Made-up files. The same index always gives the same bytes, so a file can be rebuilt from nothing.</summary>
public static class SampleFiles
{
    static readonly string[] Words = ("tea dates coffee palm sea lamp street window market notebook lecture exam bridge garden " +
        "recipe rice lemon chair morning evening train ticket photo family weekend river cloud paper pencil").Split(' ');

    public static (string Name, byte[] Bytes) Make(int i)
    {
        var r = new Random(7919 * (i + 1));
        string folder = (i / 20) switch { 0 => "Letters", 1 => "Photos", 2 => "Study", 3 => "Recipes", _ => $"Album {i / 20 - 3}" };
        return (i % 8) switch
        {
            0 or 1 => ($@"{folder}\note-{i:000}.txt", Text(r, r.Next(1_000, 24_000))),
            2 => ($@"{folder}\marks-{i:000}.csv", Csv(r)),
            3 => ($@"{folder}\page-{i:000}.html", Encoding.UTF8.GetBytes("<!doctype html><p>" + Encoding.UTF8.GetString(Text(r, 6_000)) + "</p>")),
            4 or 5 => ($@"{folder}\photo-{i:000}.jpg", JpegShaped(r, r.Next(60_000, 400_000))),
            6 => ($@"{folder}\sketch-{i:000}.bmp", Bmp(r)),
            _ => ($@"{folder}\report-{i:000}.docx", Zip(r)),
        };
    }

    static byte[] Text(Random r, int size)
    {
        var sb = new StringBuilder(size + 16);
        while (sb.Length < size) sb.Append(Words[r.Next(Words.Length)]).Append(r.Next(12) == 0 ? ".\r\n" : " ");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    static byte[] Csv(Random r)
    {
        var sb = new StringBuilder("student,quiz,mark\r\n");
        for (int i = 0; i < 400; i++) sb.Append($"student-{i:000},{r.Next(1, 9)},{r.Next(40, 101)}\r\n");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    /// <summary>Has a JPEG's outline (start, header, escaped data, end) but is not a real picture.</summary>
    static byte[] JpegShaped(Random r, int size)
    {
        var m = new MemoryStream();
        m.Write([0xFF, 0xD8, 0xFF, 0xE0, 0, 16, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0]);
        m.Write([0xFF, 0xDA, 0, 8, 1, 1, 0, 0, 63, 0]);
        while (m.Length < size) { byte b = (byte)r.Next(256); m.WriteByte(b); if (b == 0xFF) m.WriteByte(0); }
        m.Write([0xFF, 0xD9]);
        return m.ToArray();
    }

    static byte[] Bmp(Random r)
    {
        int w = 200, h = 150, body = w * h * 3;
        var b = new byte[54 + body];
        b[0] = (byte)'B'; b[1] = (byte)'M';
        BitConverter.GetBytes(b.Length).CopyTo(b, 2); b[10] = 54; b[14] = 40;
        BitConverter.GetBytes(w).CopyTo(b, 18); BitConverter.GetBytes(h).CopyTo(b, 22); b[26] = 1; b[28] = 24;
        int tint = r.Next(80);
        for (int i = 0; i < body; i++) b[54 + i] = (byte)(tint + i / (w * 3) + i % 3 * 20);
        return b;
    }

    static byte[] Zip(Random r)
    {
        var m = new MemoryStream();
        using (var z = new ZipArchive(m, ZipArchiveMode.Create, true))
        {
            var e = z.CreateEntry("word/document.xml");
            e.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            using var s = e.Open();
            s.Write(Text(r, 60_000));
        }
        return m.ToArray();
    }
}
