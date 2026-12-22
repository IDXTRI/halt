using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Makbah;

/// <summary>
/// Safe copies of the watched files. A program without a driver cannot copy a file at the moment before it changes,
/// so the copies are made ahead of time. Each copy is held open without write or delete sharing: while Makbah
/// runs, other programs cannot change or remove it.
/// </summary>
public sealed class Vault(string folder) : IDisposable
{
    public sealed record Entry(string Path, string Sha, Shape Shape, DateTime Modified);

    readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, FileStream> _blobs = [];
    readonly Lock _gate = new();
    public string Folder { get; } = Path.GetFullPath(folder);
    public string KeptFolder => Path.Combine(Folder, "locked-copies");
    public ICollection<Entry> Entries => _entries.Values;
    public long Bytes { get { lock (_gate) return _blobs.Values.Sum(b => b.Length); } }

    public Entry? Get(string path) => _entries.GetValueOrDefault(path);
    public void Forget(string path) { if (_entries.TryRemove(path, out var e)) DropUnused(e.Sha); }
    public void Move(string from, string to) { if (_entries.TryRemove(from, out var e)) { var old = Get(to); _entries[to] = e with { Path = to }; if (old != null) DropUnused(old.Sha); } }

    public static FileStream OpenShared(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);

    /// <summary>Copies a file into the vault and remembers its shape. Returns false if it was busy or changed while being copied.</summary>
    public bool Capture(string path)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            using var f = OpenShared(path);
            var before = File.GetLastWriteTimeUtc(path);
            var shape = Shape.Read(f);
            f.Position = 0;
            string sha = Convert.ToHexString(SHA256.HashData(f));
            string? oldSha = Get(path)?.Sha;
            lock (_gate)
            {
                if (!_blobs.ContainsKey(sha))
                {
                    string blob = Path.Combine(Folder, sha);
                    f.Position = 0;
                    var copy = new FileStream(blob, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
                    f.CopyTo(copy); copy.Flush();
                    copy.Position = 0;
                    if (Convert.ToHexString(SHA256.HashData(copy)) != sha) { copy.Dispose(); File.Delete(blob); return false; }
                    _blobs[sha] = copy;
                }
            }
            if (File.GetLastWriteTimeUtc(path) != before) { if (oldSha != sha) DropUnused(sha); return false; }
            _entries[path] = new Entry(path, sha, shape, before);
            if (oldSha != null && oldSha != sha) DropUnused(oldSha);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    void DropUnused(string sha)
    {
        lock (_gate)
        {
            if (_entries.Values.Any(e => e.Sha == sha) || !_blobs.Remove(sha, out var s)) return;
            s.Dispose();
            File.Delete(Path.Combine(Folder, sha));
        }
    }

    public static bool SameContent(string path, string sha)
    {
        try { using var f = OpenShared(path); return Convert.ToHexString(SHA256.HashData(f)) == sha; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>Puts one file back exactly as it was. The changed version is kept, in case the pause was a mistake.</summary>
    public bool Restore(Entry e)
    {
        try
        {
            if (File.Exists(e.Path)) { if (SameContent(e.Path, e.Sha)) return true; Keep(e.Path, move: false); }
            Directory.CreateDirectory(Path.GetDirectoryName(e.Path)!);
            using (var to = new FileStream(e.Path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            {
                lock (_gate) { var b = _blobs[e.Sha]; b.Position = 0; b.CopyTo(to); to.SetLength(b.Length); }
            }
            File.SetLastWriteTimeUtc(e.Path, e.Modified);
            return SameContent(e.Path, e.Sha);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    int _kept;
    /// <summary>Saves a changed or unknown file aside instead of destroying it.</summary>
    public bool Keep(string path, bool move)
    {
        try
        {
            Directory.CreateDirectory(KeptFolder);
            string to = Path.Combine(KeptFolder, $"{Interlocked.Increment(ref _kept):0000}-{Path.GetFileName(path)}");
            if (move) File.Move(path, to); else { using var f = OpenShared(path); using var t = File.Create(to); f.CopyTo(t); }
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>Deletes the safe copies this vault made. Kept locked copies stay. Call only when every file is fine.</summary>
    public void DeleteCopies()
    {
        lock (_gate)
        {
            foreach (var (sha, b) in _blobs) { b.Dispose(); File.Delete(Path.Combine(Folder, sha)); }
            _blobs.Clear(); _entries.Clear();
        }
        if (Directory.Exists(Folder) && !Directory.EnumerateFileSystemEntries(Folder).Any()) Directory.Delete(Folder);
    }

    public void Dispose() { lock (_gate) { foreach (var b in _blobs.Values) b.Dispose(); _blobs.Clear(); } }
}
