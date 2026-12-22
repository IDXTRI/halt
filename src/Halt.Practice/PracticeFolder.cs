using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Halt.Practice;

public enum LockStyle
{
    /// <summary>Rewrites the file where it is.</summary>
    InPlace,
    /// <summary>Writes a locked copy next to the file, then removes the original.</summary>
    Copy,
    /// <summary>Leaves the first and last 4 KB alone. Used to measure what the guard misses.</summary>
    Edges,
}

public sealed class RefusedException(string why) : Exception(why);

/// <summary>
/// The only place the practice locker can work. There is deliberately no way to pass it a folder.
/// A file is touched only when all of this is true:
///   1. this program made it and wrote it down in the list,
///   2. its bytes are still exactly the made-up bytes from that list,
///   3. it is a plain file: not a link, and with no second name (hard link),
///   4. Windows itself says its real path is inside the practice folder.
/// The key is saved before the first file is locked, so everything can be undone.
/// </summary>
public sealed unsafe class PracticeFolder
{
    public const string FolderName = "halt-practice";
    public const string LockedEnding = ".practice-locked";
    const int Edge = 4096;

    public sealed record Item(int Index, string Name, long Size, string Sha256);
    sealed record Book(string MadeBy, string Key, List<Item> Items);

    public string Root { get; }
    public string Files => Path.Combine(Root, "files");
    public string JournalPath => Path.Combine(Root, "journal.txt");
    string BookPath => Path.Combine(Root, "undo.json");
    readonly Book _book;
    public IReadOnlyList<Item> Items => _book.Items;

    public static string FixedRoot => Path.Combine(FinalPathOfFolder(Path.GetTempPath()), FolderName);

    PracticeFolder(string root, Book book) { Root = root; _book = book; }

    public static PracticeFolder Create(int count)
    {
        if (count is < 1 or > 400) throw new RefusedException("The practice folder holds 1 to 400 files.");
        string root = FixedRoot;
        if (Directory.Exists(root)) Remove();
        Directory.CreateDirectory(Path.Combine(root, "files"));
        RequireRealRoot(root);
        var made = Enumerable.Range(0, count).Select(SampleFiles.Make).ToList();
        var book = new Book(FolderName, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), made.Select((m, i) => new Item(i, m.Name, m.Bytes.Length, Hash(m.Bytes))).ToList());
        // The list goes first, so a start that is cut off is still recognisable as ours.
        File.WriteAllText(Path.Combine(root, "undo.json"), JsonSerializer.Serialize(book, new JsonSerializerOptions { WriteIndented = true }));
        foreach (var (name, bytes) in made)
        {
            string path = Path.Combine(root, "files", name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var f = new FileStream(path, FileMode.CreateNew);
            f.Write(bytes);
        }
        return new PracticeFolder(root, book);
    }

    public static PracticeFolder Open()
    {
        string root = FixedRoot, book = Path.Combine(root, "undo.json");
        if (!File.Exists(book)) throw new RefusedException("There is no practice folder yet. Run: halt-practice create");
        RequireRealRoot(root);
        var b = JsonSerializer.Deserialize<Book>(File.ReadAllText(book));
        if (b is null || b.MadeBy != FolderName || b.Key.Length != 64) throw new RefusedException("The practice list is not one of mine.");
        return new PracticeFolder(root, b);
    }

    /// <summary>Removes the practice folder, but only if it is ours and contains no links.</summary>
    public static void Remove()
    {
        string root = FixedRoot;
        if (!Directory.Exists(root)) return;
        RequireRealRoot(root);
        if (!File.Exists(Path.Combine(root, "undo.json")) && Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Any())
            throw new RefusedException("That folder has files but no practice list, so it may not be mine.");
        foreach (var e in new DirectoryInfo(root).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
            if (e.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new RefusedException($"There is a link inside the practice folder: {e.Name}");
        for (int i = 0; ; i++)
        {
            try
            {
                // The list goes last, so a half-finished removal is still recognisable as ours.
                if (Directory.Exists(Path.Combine(root, "files"))) Directory.Delete(Path.Combine(root, "files"), true);
                Directory.Delete(root, true);
                return;
            }
            catch (IOException) when (i < 20) { Thread.Sleep(50); }
            catch (UnauthorizedAccessException) when (i < 20) { Thread.Sleep(50); }
        }
    }

    /// <summary>Locks one listed file. The journal line is written first, so tests know the truth independently of the guard.</summary>
    public void Lock(Item item, LockStyle style)
    {
        if (style == LockStyle.Edges && item.Size <= 2 * Edge) return; // nothing between the edges
        string path = SafePath(item);
        using (var h = OpenChecked(path))
        {
            var bytes = ReadAll(h);
            if (Hash(bytes) != item.Sha256) throw new RefusedException($"{item.Name} no longer holds my made-up bytes, so I leave it alone.");
            File.AppendAllText(JournalPath, $"{DateTime.UtcNow.Ticks} {item.Index}\n");
            Scramble(bytes, item.Index, style == LockStyle.Edges ? Edge : 0);
            if (style != LockStyle.Copy) { RandomAccess.Write(h, bytes, 0); return; }
            using (var copy = new FileStream(path + LockedEnding, FileMode.CreateNew)) copy.Write(bytes);
            int yes = 1; // delete through the same checked handle, so nothing can be swapped in between
            if (!SetFileInformationByHandle(h, 4, &yes, 4)) throw new IOException("could not remove the original");
        }
    }

    /// <summary>Puts every listed file back. Returns how many needed work.</summary>
    public int Undo()
    {
        int n = 0;
        foreach (var item in Items)
        {
            string path = SafePath(item), locked = path + LockedEnding;
            bool hasCopy = File.Exists(locked);
            if (!hasCopy && IsIntact(item)) continue;
            byte[]? good = null;
            string from = hasCopy ? locked : path;
            if (File.Exists(from))
            {
                using var h = OpenChecked(from);
                foreach (int edge in new[] { 0, Edge })
                {
                    var b = ReadAll(h);
                    Scramble(b, item.Index, edge);
                    if (Hash(b) == item.Sha256) { good = b; break; }
                }
            }
            good ??= SampleFiles.Make(item.Index).Bytes; // half-written file: make it again
            if (File.Exists(path)) { using var h = OpenChecked(path); RandomAccess.SetLength(h, good.Length); RandomAccess.Write(h, good, 0); }
            else { using var f = new FileStream(path, FileMode.CreateNew); f.Write(good); }
            if (hasCopy) { using (OpenChecked(locked)) { } File.Delete(locked); }
            n++;
        }
        return n;
    }

    public bool IsIntact(Item item)
    {
        try
        {
            using var f = new FileStream(SafePath(item), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return f.Length == item.Size && Convert.ToHexString(SHA256.HashData(f)) == item.Sha256;
        }
        catch (IOException) { return false; }
    }

    public int CountIntact() => Items.Count(IsIntact);

    /// <summary>When each file was about to be locked, straight from the journal.</summary>
    public List<DateTime> LockTimes() => File.Exists(JournalPath)
        ? File.ReadAllLines(JournalPath).Select(l => new DateTime(long.Parse(l.Split(' ')[0]), DateTimeKind.Utc)).ToList() : [];

    // ---- checks ----

    string SafePath(Item item)
    {
        string full = Path.GetFullPath(Path.Combine(Files, item.Name));
        if (!full.StartsWith(Files + @"\", StringComparison.OrdinalIgnoreCase)) throw new RefusedException($"{item.Name} points outside the practice folder.");
        return full;
    }

    static SafeFileHandle OpenChecked(string path)
    {
        // Read, write and delete; no sharing for writers; open a link itself instead of following it.
        var h = CreateFileW(path, 0xC0010000, 1, 0, 3, 0x00200000, 0);
        if (h.IsInvalid) throw new IOException($"could not open {path}", Marshal.GetLastWin32Error());
        try
        {
            if (!GetFileInformationByHandle(h, out var info)) throw new IOException("could not inspect the file");
            if ((info.Attributes & 0x400) != 0) throw new RefusedException($"{path} is a link.");
            if ((info.Attributes & 0x10) != 0) throw new RefusedException($"{path} is a folder.");
            if (info.Links != 1) throw new RefusedException($"{path} has a second name somewhere else (hard link).");
            if (!string.Equals(FinalPath(h), path, StringComparison.OrdinalIgnoreCase)) throw new RefusedException($"{path} really lives somewhere else.");
            return h;
        }
        catch { h.Dispose(); throw; }
    }

    static void RequireRealRoot(string root)
    {
        foreach (var p in new[] { root, Path.Combine(root, "files") })
            if (Directory.Exists(p) && !string.Equals(FinalPathOfFolder(p), p, StringComparison.OrdinalIgnoreCase))
                throw new RefusedException("The practice folder is a link to somewhere else.");
    }

    // ---- reversible scrambling: AES in counter mode with the saved key ----

    void Scramble(byte[] data, int index, int edge)
    {
        using var aes = Aes.Create();
        aes.Key = Convert.FromHexString(_book.Key);
        var counter = new byte[16];
        BitConverter.GetBytes(index).CopyTo(counter, 0);
        int start = edge, end = data.Length - edge;
        if (end <= start) return;
        var pads = new byte[(end - start + 15) / 16 * 16];
        for (int b = 0; b < pads.Length / 16; b++) { BitConverter.GetBytes(b).CopyTo(counter, 8); counter.CopyTo(pads, b * 16); }
        pads = aes.EncryptEcb(pads, PaddingMode.None);
        for (int i = start; i < end; i++) data[i] ^= pads[i - start];
    }

    static byte[] ReadAll(SafeFileHandle h) { var b = new byte[RandomAccess.GetLength(h)]; int n = 0; while (n < b.Length) n += RandomAccess.Read(h, b.AsSpan(n), n); return b; }
    static string Hash(byte[] b) => Convert.ToHexString(SHA256.HashData(b));

    static string FinalPathOfFolder(string dir)
    {
        using var h = CreateFileW(dir, 0x80, 7, 0, 3, 0x02000000, 0);
        if (h.IsInvalid) throw new IOException($"could not open {dir}");
        return FinalPath(h);
    }
    static string FinalPath(SafeFileHandle h)
    {
        char* b = stackalloc char[2048];
        int n = GetFinalPathNameByHandleW(h, b, 2048, 0);
        if (n is <= 0 or >= 2048) throw new IOException("could not resolve the real path");
        var s = new string(b, 0, n);
        return (s.StartsWith(@"\\?\") ? s[4..] : s).TrimEnd('\\');
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)] struct FileInfoRaw { public uint Attributes; public long C, A, W; public uint Serial, SizeHigh, SizeLow, Links, IdHigh, IdLow; }
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFileW(string p, uint access, uint share, nint sa, uint mode, uint flags, nint t);
    [DllImport("kernel32", SetLastError = true)] static extern bool GetFileInformationByHandle(SafeFileHandle h, out FileInfoRaw info);
    [DllImport("kernel32", SetLastError = true)] static extern bool SetFileInformationByHandle(SafeFileHandle h, int cls, void* data, int len);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern int GetFinalPathNameByHandleW(SafeFileHandle h, char* path, int len, int flags);
}
