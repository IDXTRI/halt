using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using Makbah.Practice;

namespace Makbah.Bench;

/// <summary>Ordinary heavy work, done by real programs inside a watched folder. None of it may be paused.</summary>
static class Normal
{
    public sealed record Job(string Name, string What, Action<string> Do);
    public sealed record Outcome(string Name, string What, bool Finished, int Accused, int Paused, int SeenAsLocked, int Knocks, double Seconds, string? Problem);

    static readonly string Sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
    static readonly string Git = Find("git.exe"), Gzip = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Find("git.exe")))!, "usr", "bin", "gzip.exe");

    public static readonly Job[] Jobs =
    [
        new("zip", "Zip the folder into itself (Windows tar)", d => Run(d, $@"{Sys}\tar.exe", "-a", "-c", "-f", "all.zip", "Letters", "Photos", "Study")),
        new("zip-and-delete", "Zip the folder, then delete the originals", d => { Run(d, $@"{Sys}\tar.exe", "-a", "-c", "-f", "all.zip", "Letters", "Photos", "Study"); Run(d, $@"{Sys}\cmd.exe", "/c", "rd /s /q Letters & rd /s /q Photos & rd /s /q Study"); }),
        new("gzip-each", "Replace every file with a .gz version", d => Run(d, Gzip, "-r", "Letters", "Photos", "Study")),
        new("copy", "Copy everything to a second folder (robocopy)", d => Run(d, [0, 1], $@"{Sys}\robocopy.exe", d, Path.Combine(d, "Backup"), "/E", "/XD", Path.Combine(d, "Backup"), "/NFL", "/NDL", "/NP")),
        new("photo-export", "Save every photo again, smaller, over the original", d => Run(d, Environment.ProcessPath!, "job-photos", d)),
        new("rewrite-text", "Change a word in every text file", d => Run(d, Environment.ProcessPath!, "job-text", d)),
        new("rename", "Rename every file and move the folders", d => Run(d, $@"{Sys}\cmd.exe", "/c", "ren Letters\\*.txt *.old & ren Photos Pictures & move Study Letters\\")),
        new("git", "Commit, switch branches five times, clean up (git)", GitWork),
        new("build", "Build a small C# program (dotnet build)", d => { Directory.CreateDirectory(Path.Combine(d, "app")); File.WriteAllText(Path.Combine(d, "app", "app.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net9.0</TargetFramework></PropertyGroup></Project>"); File.WriteAllText(Path.Combine(d, "app", "a.cs"), "System.Console.WriteLine(1);"); Run(Path.Combine(d, "app"), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + @"\dotnet\dotnet.exe", "build", "--nologo", "-v", "q", "-nodeReuse:false", "-p:UseSharedCompilation=false"); }),
    ];

    static void GitWork(string d)
    {
        void G(params string[] a) => Run(d, Git, ["-c", "user.name=test", "-c", "user.email=test@example.invalid", "-c", "core.autocrlf=false", "-c", "gc.auto=0", .. a]);
        G("init", "-q", "-b", "one"); G("add", "."); G("commit", "-q", "-m", "one");
        G("checkout", "-q", "-b", "two"); Run(d, Environment.ProcessPath!, "job-text", d); G("rm", "-r", "-f", "-q", "Photos"); G("commit", "-q", "-a", "-m", "two");
        for (int i = 0; i < 5; i++) G("checkout", "-q", i % 2 == 0 ? "one" : "two");
        G("gc", "-q");
    }

    static string Find(string exe) => Environment.GetEnvironmentVariable("PATH")!.Split(';').Select(p => Path.Combine(p, exe)).Where(File.Exists)
        .Select(p => p.Contains("mingw64") ? Path.GetFullPath(Path.Combine(Path.GetDirectoryName(p)!, @"..\..\cmd\git.exe")) : p).FirstOrDefault(File.Exists) ?? @"C:\Program Files\Git\cmd\git.exe";

    static void Run(string dir, string exe, params string[] args) => Run(dir, [0], exe, args);
    static void Run(string dir, int[] fine, string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(40_000)) { p.Kill(true); throw new Exception($"{Path.GetFileName(exe)} did not finish in 40 s"); }
        if (!fine.Contains(p.ExitCode)) throw new Exception($"{Path.GetFileName(exe)} exit {p.ExitCode}: {(e.Result + o.Result).Trim()}");
    }

    /// <summary>Same mix as the practice files, but the photos are real pictures.</summary>
    static void Fill(string d)
    {
        for (int i = 0; i < 60; i++)
        {
            var (name, bytes) = SampleFiles.Make(i);
            string p = Path.Combine(d, name); Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            if (name.EndsWith(".jpg")) SavePhoto(p, i); else File.WriteAllBytes(p, bytes);
        }
    }

    static void SavePhoto(string path, int seed)
    {
        var r = new Random(seed);
        using var b = new Bitmap(640, 480);
        using (var g = Graphics.FromImage(b))
            for (int i = 0; i < 400; i++) { using var c = new SolidBrush(Color.FromArgb(r.Next(256), r.Next(256), r.Next(256))); g.FillEllipse(c, r.Next(640), r.Next(480), r.Next(5, 90), r.Next(5, 90)); }
        b.Save(path, ImageFormat.Jpeg);
    }

    public static void PhotoJob(string d)
    {
        var enc = ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid);
        foreach (var f in Directory.GetFiles(d, "*.jpg", SearchOption.AllDirectories))
        {
            using var m = new MemoryStream(File.ReadAllBytes(f)); using var b = new Bitmap(m); using var small = new Bitmap(b, 480, 360);
            using var q = new EncoderParameters(1) { Param = { [0] = new EncoderParameter(Encoder.Quality, 60L) } };
            small.Save(f, enc, q);
        }
    }

    public static void TextJob(string d)
    {
        foreach (var f in Directory.GetFiles(d, "*.*", SearchOption.AllDirectories).Where(f => f.EndsWith(".txt") || f.EndsWith(".csv") || f.EndsWith(".html")))
            File.WriteAllText(f, File.ReadAllText(f).Replace("tea", "coffee").Replace("mark", "score"));
    }

    /// <param name="alarm">Raise the alarm first, so the program meets a door on every file.</param>
    public static Outcome Try(Job j, string work, bool alarm)
    {
        string dir = Path.Combine(work, "normal", j.Name + (alarm ? "-alarm" : "")), files = Path.Combine(dir, "files");
        if (Directory.Exists(dir)) Clear(dir);
        Directory.CreateDirectory(files); Fill(files);
        using var guard = new Guard(files, Path.Combine(dir, "vault"), Brake.OnlyStartedBy(Environment.ProcessId));
        if (alarm) guard.RaiseAlarmForTest();
        var clock = Stopwatch.StartNew(); string? problem = null;
        try { j.Do(files); } catch (Exception e) { problem = e.Message; }
        double took = clock.Elapsed.TotalSeconds;
        Thread.Sleep(1500); // let late events arrive
        var o = new Outcome(j.Name, j.What, problem is null, guard.Verdicts.Count, guard.Paused.Count, guard.LockedSeen, guard.Knocks, took, problem);
        foreach (var p in guard.Paused) p.Resume();
        return o;
    }

    /// <summary>One ordinary job in an unwatched folder, just to keep the PC busy.</summary>
    public static void Busy(string job, string dir)
    {
        if (Directory.Exists(dir)) Clear(dir);
        Directory.CreateDirectory(dir); Fill(dir);
        Jobs.First(j => j.Name == job).Do(dir);
    }

    static void Clear(string dir)
    {
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); // git marks its files read-only
        Directory.Delete(dir, true);
    }
}
