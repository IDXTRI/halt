using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Halt.Practice;

namespace Halt.Tests;

public sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("halt-test-").FullName;
    public string File(string name, byte[] bytes) { string p = System.IO.Path.Combine(Path, name); System.IO.File.WriteAllBytes(p, bytes); return p; }
    public string File(string name, string text) => File(name, Encoding.UTF8.GetBytes(text));
    public void Dispose() => Directory.Delete(Path, true);
}

public class ShapeTests
{
    static byte[] Noise(int n) { var b = new byte[n]; new Random(5).NextBytes(b); return b; }
    static Shape Of(byte[] b)
    {
        using var t = new TempFolder();
        using var f = Vault.OpenShared(t.File("x", b));
        return Shape.Read(f);
    }
    static byte[] Sample(string ending) => Enumerable.Range(0, 60).Select(SampleFiles.Make).First(s => s.Name.EndsWith(ending) && s.Bytes.Length > 9000).Bytes;

    [Theory, InlineData(".txt"), InlineData(".jpg"), InlineData(".bmp"), InlineData(".docx")]
    public void A_file_that_turns_into_noise_counts_as_locked(string ending)
    {
        var b = Sample(ending);
        Assert.True(Of(b).TurnedInto(Of(Noise(b.Length)), false));
    }

    [Theory, InlineData(".txt"), InlineData(".jpg"), InlineData(".bmp"), InlineData(".docx")]
    public void A_file_that_stays_the_same_kind_is_fine(string ending)
    {
        var two = Enumerable.Range(0, 80).Select(SampleFiles.Make).Where(s => s.Name.EndsWith(ending)).Take(2).ToList();
        Assert.False(Of(two[0].Bytes).TurnedInto(Of(two[1].Bytes), true));
    }

    [Fact] public void Tiny_text_that_becomes_binary_counts_as_locked() => Assert.True(Of("hello, this is a small note"u8.ToArray()).TurnedInto(Of(Noise(27)), false));
    [Fact] public void Text_replaced_by_gzip_is_not_locked()
    {
        var m = new MemoryStream(); using (var g = new GZipStream(m, CompressionMode.Compress, true)) g.Write(Sample(".txt"));
        Assert.False(Of(Sample(".txt")).TurnedInto(Of(m.ToArray()), true));
    }
    [Fact] public void Arabic_text_is_text() => Assert.Equal(Kind.Text, Of(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("برنامج يحمي الملفات. ", 400)))).Kind);
    [Fact] public void Half_written_text_is_not_locked() { var b = Sample(".txt"); Assert.False(Of(b).TurnedInto(Of(b[..(b.Length / 2)]), false)); }

    [Fact] public void Known_miss_zip_file_scrambled_only_in_the_middle()
    {
        var b = Sample(".docx"); var c = (byte[])b.Clone();
        Noise(b.Length - 8192).CopyTo(c, 4096);
        Assert.False(Of(b).TurnedInto(Of(c), true)); // if this starts to fail, the README's list of misses is out of date
    }
}

public class VaultTests
{
    [Fact] public void Restores_exact_bytes_and_time_and_keeps_the_changed_version()
    {
        using var t = new TempFolder(); using var v = new TempFolder(); using var vault = new Vault(v.Path);
        string p = t.File("a.txt", "the real text"); var time = new DateTime(2026, 5, 1, 10, 0, 0, DateTimeKind.Utc); File.SetLastWriteTimeUtc(p, time);
        Assert.True(vault.Capture(p));
        File.WriteAllText(p, "damaged, and longer than before");
        Assert.True(vault.Restore(vault.Get(p)!));
        Assert.Equal("the real text", File.ReadAllText(p));
        Assert.Equal(time, File.GetLastWriteTimeUtc(p));
        Assert.Equal("damaged, and longer than before", File.ReadAllText(Directory.GetFiles(vault.KeptFolder).Single()));
    }

    [Fact] public void Other_programs_cannot_change_or_delete_a_safe_copy()
    {
        using var t = new TempFolder(); using var v = new TempFolder(); using var vault = new Vault(v.Path);
        vault.Capture(t.File("a.txt", "keep me"));
        string blob = Directory.GetFiles(v.Path).Single();
        Assert.Throws<IOException>(() => File.WriteAllText(blob, "x"));
        Assert.Throws<IOException>(() => File.Delete(blob));
    }

    [Fact] public void Old_copies_are_dropped_when_no_file_needs_them()
    {
        using var t = new TempFolder(); using var v = new TempFolder(); using var vault = new Vault(v.Path);
        string p = t.File("a.txt", "one"); vault.Capture(p); File.WriteAllText(p, "two"); vault.Capture(p);
        Assert.Single(Directory.GetFiles(v.Path));
    }
}

public class DoorTests
{
    [Fact] public void A_door_holds_the_visitor_until_we_are_done()
    {
        using var t = new TempFolder(); string p = t.File("a.txt", "x"); string? who = null;
        using var doors = new Doors(path => { who = path; Thread.Sleep(80); });
        Assert.True(doors.Put(p));
        var c = Stopwatch.StartNew();
        Assert.Equal("x", File.ReadAllText(p));
        Assert.True(c.ElapsedMilliseconds >= 70, $"waited only {c.ElapsedMilliseconds} ms");
        Assert.Equal(p, who);
    }
    [Fact] public void Knows_whether_another_program_has_the_file_open()
    {
        using var t = new TempFolder(); string p = t.File("a.txt", "x");
        Assert.False(Native.InUse(p));
        using var c = Process.Start(new ProcessStartInfo("powershell", $"-NoProfile -Command \"$f=[IO.File]::Open('{p}','Open','Write','ReadWrite'); 'open'; Start-Sleep 20\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        try { Assert.Equal("open", c.StandardOutput.ReadLine()); Assert.True(Native.InUse(p)); }
        finally { c.Kill(); c.WaitForExit(); }
        Assert.False(Native.InUse(p));
    }
    [Fact] public void A_visitor_does_not_meet_the_same_door_over_and_over()
    {
        using var t = new TempFolder(); string p = t.File("a.txt", "x"); int knocks = 0; Doors? doors = null;
        using var d = doors = new Doors(_ => { Interlocked.Increment(ref knocks); Thread.Sleep(2); }, path => doors!.Put(path)); // put back at once, as the guard does
        // On a busy PC a visitor wakes up late. If the door is back before that, the visitor never gets in.
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(1.5));
        var busy = Enumerable.Range(0, Environment.ProcessorCount).Select(_ => new Thread(() => { while (!stop.IsCancellationRequested) { } }) { IsBackground = true }).ToList();
        int most = 0, visits = 0;
        var visitor = new Thread(() => { while (!stop.IsCancellationRequested) { doors.Put(p); Volatile.Write(ref knocks, 0); File.ReadAllText(p); most = Math.Max(most, Volatile.Read(ref knocks)); visits++; } }) { IsBackground = true };
        busy.ForEach(b => b.Start()); visitor.Start();
        Assert.True(visitor.Join(20_000), "the visitor never got in"); busy.ForEach(b => b.Join());
        Assert.True(most <= 12, $"one visit met the door {most} times ({visits} visits)");
    }
    [Fact] public void Removing_a_door_is_not_a_knock()
    {
        using var t = new TempFolder(); string p = t.File("a.txt", "x"); int knocks = 0; using var doors = new Doors(_ => knocks++);
        for (int i = 0; i < 50; i++) { Assert.True(doors.Put(p)); doors.Remove(p); }
        File.ReadAllText(p); Thread.Sleep(50);
        Assert.Equal(0, knocks);
    }
}

public class RuleTests
{
    [Fact] public void Refuses_folders_that_are_too_much()
    {
        using var v = new TempFolder();
        foreach (var bad in new[] { @"C:\", Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + @"\Git",
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"C:\Users", @"Z:\not-there" })
            Assert.Throws<RefusedException>(() => WatchRules.Check(bad, v.Path, 4000, 1 << 30));
    }
    [Fact] public void Refuses_a_vault_inside_the_watched_folder()
    {
        using var t = new TempFolder();
        Assert.Throws<RefusedException>(() => WatchRules.Check(t.Path, Path.Combine(t.Path, "vault"), 10, 1000));
        Assert.Throws<RefusedException>(() => WatchRules.Check(t.Path, Path.GetDirectoryName(t.Path)!, 10, 1000));
    }
    [Fact] public void Refuses_too_many_files() { using var t = new TempFolder(); using var v = new TempFolder(); for (int i = 0; i < 4; i++) t.File($"{i}", "x"); Assert.Throws<RefusedException>(() => WatchRules.Check(t.Path, v.Path, 3, 1000)); }
}

public class BrakeTests
{
    static Process Ping() => Process.Start(new ProcessStartInfo("ping", "-n 3 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
    static Dictionary<int, Native.Proc> All() => Native.Processes().ToDictionary(p => p.Pid);

    [Fact] public void Pauses_and_resumes_our_own_child()
    {
        using var child = Ping(); var all = All();
        var (paused, problem) = Brake.OnlyStartedBy(Environment.ProcessId).Pause(all[child.Id], all);
        Assert.Null(problem);
        Assert.False(child.WaitForExit(3500)); // it would have ended after about two seconds
        paused!.Resume();
        Assert.True(child.WaitForExit(5000));
    }

    [Fact] public void Never_touches_windows_itself_or_programs_it_was_not_given()
    {
        var all = All(); var open = Brake.OrdinaryPrograms; var ours = Brake.OnlyStartedBy(Environment.ProcessId);
        foreach (var name in new[] { "System", "explorer.exe", "lsass.exe", "csrss.exe", "svchost.exe" })
            foreach (var p in all.Values.Where(p => p.Name == name)) Assert.NotNull(open.WhyNot(p, all));
        Assert.NotNull(open.WhyNot(all[Environment.ProcessId], all));
        var me = all[Environment.ProcessId];
        if (all.TryGetValue(me.ParentPid, out var parent)) Assert.NotNull(open.WhyNot(parent, all));
        Assert.All(all.Values.Where(p => p.Pid != Environment.ProcessId && !Brake.StartedBy(p, Environment.ProcessId, all)), p => Assert.NotNull(ours.WhyNot(p, all)));
        Assert.All(all.Values, p => Assert.NotNull(Brake.TellOnly.WhyNot(p, all)));
    }

    [Fact] public void A_reused_process_number_is_not_paused()
    {
        using var child = Ping(); var all = All(); var p = all[child.Id];
        var (paused, problem) = Brake.OnlyStartedBy(Environment.ProcessId).Pause(p with { Created = p.Created + 1 }, all);
        Assert.Null(paused); Assert.NotNull(problem);
        Assert.True(child.WaitForExit(5000));
    }
}
