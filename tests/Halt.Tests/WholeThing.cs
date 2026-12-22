using System.Diagnostics;
using Halt.Practice;

namespace Halt.Tests;

/// <summary>Everything here uses the one practice folder, so it runs one test at a time.</summary>
[Collection("practice"), Trait("Uses", "PracticeFolder")]
public sealed class PracticeLockerTests : IDisposable
{
    readonly PracticeFolder _f = PracticeFolder.Create(8);
    public void Dispose() => PracticeFolder.Remove();

    [Fact]
    public void A_start_that_was_cut_off_is_still_recognised_as_ours()
    {
        for (int stopAt = 1; stopAt <= 101; stopAt += 50)
        {
            PracticeFolder.Remove();
            using (var making = PracticeRun.StartLocker("create", "--files", "400"))
            {
                while (!making.HasExited && !(Directory.Exists(_f.Files) && Directory.EnumerateFiles(_f.Files, "*", SearchOption.AllDirectories).Count() >= stopAt)) Thread.Yield();
                Assert.False(making.HasExited, "it finished before the test could cut it off");
                making.Kill(); making.WaitForExit();
            }
            PracticeFolder.Remove();
            Assert.False(Directory.Exists(_f.Root));
        }
    }
    string PathOf(int i) => Path.Combine(_f.Files, _f.Items[i].Name);
    static void Cmd(string line) { using var p = Process.Start(new ProcessStartInfo("cmd", "/c " + line) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!; p.WaitForExit(); Assert.Equal(0, p.ExitCode); }

    [Theory, InlineData(LockStyle.InPlace), InlineData(LockStyle.Copy), InlineData(LockStyle.Edges)]
    public void Undo_brings_back_every_byte(LockStyle style)
    {
        foreach (var i in _f.Items) _f.Lock(i, style);
        Assert.True(_f.CountIntact() < 8);
        PracticeFolder.Open().Undo();
        Assert.Equal(8, _f.CountIntact());
        Assert.Equal(8, Directory.GetFiles(_f.Files, "*", SearchOption.AllDirectories).Length);
    }

    [Fact] public void Refuses_a_file_whose_bytes_are_not_its_own()
    {
        File.WriteAllText(PathOf(0), "something a person wrote");
        Assert.Throws<Practice.RefusedException>(() => _f.Lock(_f.Items[0], LockStyle.InPlace));
        Assert.Equal("something a person wrote", File.ReadAllText(PathOf(0)));
    }

    [Fact] public void Refuses_a_hard_link_to_a_file_elsewhere()
    {
        using var t = new TempFolder(); string outside = t.File("mine.txt", File.ReadAllBytes(PathOf(0)));
        File.Delete(PathOf(0)); Cmd($"mklink /H \"{PathOf(0)}\" \"{outside}\"");
        Assert.Throws<Practice.RefusedException>(() => _f.Lock(_f.Items[0], LockStyle.InPlace));
        Assert.Equal(_f.Items[0].Sha256, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(outside))));
        File.Delete(PathOf(0));
    }

    [Fact] public void Refuses_a_folder_that_is_a_link_to_somewhere_else()
    {
        using var t = new TempFolder(); string letters = Path.Combine(_f.Files, "Letters");
        foreach (var file in Directory.GetFiles(letters)) File.Copy(file, Path.Combine(t.Path, Path.GetFileName(file)));
        Directory.Delete(letters, true); Cmd($"mklink /J \"{letters}\" \"{t.Path}\"");
        try
        {
            Assert.Throws<Practice.RefusedException>(() => _f.Lock(_f.Items[0], LockStyle.InPlace));
            Assert.Throws<Practice.RefusedException>(PracticeFolder.Remove);
        }
        finally { Directory.Delete(letters); }
    }

    [Fact] public void Refuses_a_list_that_points_outside()
    {
        var bad = _f.Items[0] with { Name = @"..\..\elsewhere.txt" };
        Assert.Throws<Practice.RefusedException>(() => _f.Lock(bad, LockStyle.InPlace));
    }

    [Fact] public void The_program_ignores_any_folder_given_to_it()
    {
        using var t = new TempFolder(); string mine = t.File("mine.txt", "not yours");
        using var p = PracticeRun.StartLocker("lock", t.Path, "--folder", t.Path); p.WaitForExit();
        Assert.Equal("not yours", File.ReadAllText(mine));
    }
}

[Collection("practice"), Trait("Uses", "PracticeFolder")]
public sealed class GuardTests : IDisposable
{
    readonly TempFolder _v = new();
    string VaultPath => Path.Combine(_v.Path, "vault");
    public void Dispose() { _v.Dispose(); PracticeFolder.Remove(); }

    [Theory, InlineData("inplace"), InlineData("copy"), InlineData("edges")]
    public void Stops_the_locker_and_brings_everything_back(string style)
    {
        var r = PracticeRun.Run(VaultPath, 120, style);
        Assert.Equal(1, r.Paused);
        Assert.Equal(["halt-practice.exe"], r.Verdicts);
        Assert.True(r.LockedBeforePause < 120);
        Assert.Equal(120, r.IntactAtEnd);
    }

    [Fact] public void By_default_it_only_tells_and_can_still_restore_afterwards()
    {
        var p = PracticeFolder.Create(40);
        using var g = new Guard(p.Files, VaultPath, Brake.TellOnly);
        using (var l = PracticeRun.StartLocker("lock")) Assert.True(l.WaitForExit(15_000));
        Thread.Sleep(500);
        Assert.Empty(g.Paused); Assert.Single(g.Verdicts);
        Assert.Contains(g.Log.Lines, l => l.What == "not-paused");
        g.PutThingsRight();
        Assert.Equal(40, p.CountIntact());
    }

    [Fact] public void Forgiving_a_program_lets_it_finish()
    {
        var p = PracticeFolder.Create(60);
        using var g = new Guard(p.Files, VaultPath, Brake.OnlyStartedBy(Environment.ProcessId));
        using var l = PracticeRun.StartLocker("lock", "--delay", "10");
        Assert.True(SpinWait.SpinUntil(() => g.Paused.Count > 0, 10_000));
        try
        {
            Assert.False(l.WaitForExit(700));
            g.Forgive(g.Paused[0]);
            Assert.True(l.WaitForExit(15_000)); // and it is not paused a second time
            Assert.Single(g.Paused);
        }
        finally { if (!l.HasExited) l.Kill(); l.WaitForExit(); }
    }

    [Fact] public void A_real_edit_becomes_the_new_safe_copy()
    {
        var p = PracticeFolder.Create(4); string f = Path.Combine(p.Files, p.Items[0].Name);
        using var g = new Guard(p.Files, VaultPath, Brake.TellOnly, new() { Settle = TimeSpan.FromMilliseconds(100) });
        File.WriteAllText(f, "my new letter");
        Assert.True(SpinWait.SpinUntil(() => g.Vault.Get(f)?.Shape.Size == 13, 5000));
        Assert.Equal(0, g.LockedSeen);
    }
}
