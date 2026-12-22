namespace Makbah;

public sealed class RefusedException(string why) : Exception(why);

/// <summary>Limits on which folder may be watched, so a slip can never turn into watching the whole PC.</summary>
public static class WatchRules
{
    public static string Check(string folder, string vault, int maxFiles, long maxBytes)
    {
        if (!Directory.Exists(folder)) throw new RefusedException($"There is no folder at {folder}.");
        string real = Native.RealFolder(folder) ?? throw new RefusedException("Windows would not say where that folder really is.");
        if (real.StartsWith(@"\\")) throw new RefusedException("Network folders are not supported.");
        if (Path.GetPathRoot(real)!.TrimEnd('\\').Equals(real, StringComparison.OrdinalIgnoreCase)) throw new RefusedException("A whole drive is too much. Choose one folder.");
        foreach (var sf in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData })
        {
            string s = Environment.GetFolderPath(sf);
            if (s != "" && (Inside(real, s) || Inside(s, real))) throw new RefusedException($"{real} belongs to Windows or to installed programs.");
        }
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (Inside(home, real)) throw new RefusedException("That covers the whole user folder. Choose one folder inside it.");
        string v = Path.GetFullPath(vault);
        if (Inside(v, real) || Inside(real, v)) throw new RefusedException("The safe copies must live outside the watched folder.");
        int n = 0; long bytes = 0;
        foreach (var f in Files(real)) { n++; bytes += f.Length; if (n > maxFiles || bytes > maxBytes) throw new RefusedException($"That folder is too big for this version (limit {maxFiles:N0} files or {maxBytes >> 20:N0} MB)."); }
        return real;
    }

    /// <summary>Is a the same as b, or somewhere under it?</summary>
    public static bool Inside(string a, string b) => (a.TrimEnd('\\') + '\\').StartsWith(b.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase);

    static readonly EnumerationOptions Walk = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
    /// <summary>All plain files under a folder. Links are never followed.</summary>
    public static IEnumerable<FileInfo> Files(string root) => new DirectoryInfo(root).EnumerateFiles("*", Walk);
}
