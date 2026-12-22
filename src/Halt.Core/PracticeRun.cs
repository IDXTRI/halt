using System.Diagnostics;
using Halt.Practice;

namespace Halt;

/// <summary>
/// One full rehearsal: make practice files, start the guard, start the practice locker, see what happens.
/// The counts come from the locker's own journal and file list, not from the guard.
/// </summary>
public static class PracticeRun
{
    public sealed record Result(int Files, int LockedBeforePause, double? MsToPause, int IntactWhilePaused, int IntactAtEnd, int IntactAfterAsking, int Paused,
        List<string> Verdicts, int Knocks, List<RunLog.Line> Lines, List<string> Names, long Bytes);

    public const string LockerName = "halt-practice.exe";
    /// <summary>Has the locker itself been paused?</summary>
    public static bool Caught(Guard g) => g.Paused.Any(p => p.Name == LockerName);
    public static string LockerExe => Path.Combine(AppContext.BaseDirectory, LockerName);

    public static Process StartLocker(params string[] args)
    {
        var psi = new ProcessStartInfo(LockerExe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return Process.Start(psi)!;
    }

    /// <param name="attack">Runs the locking; by default one practice locker at full speed. Must return when it is over.</param>
    public static Result Run(string vault, int files = 160, string style = "inplace", int delayMs = 0, GuardOptions? options = null,
        Action<Guard, PracticeFolder>? attack = null, Brake? brake = null)
    {
        if (Directory.Exists(vault)) Directory.Delete(vault, true);
        var practice = PracticeFolder.Create(files);
        var log = new RunLog();
        using var guard = new Guard(practice.Files, vault, brake ?? Brake.OnlyStartedBy(Environment.ProcessId), options, log);
        using var braked = new ManualResetEventSlim();
        guard.Braked += p => { if (p.Name == LockerName) braked.Set(); };
        Thread.Sleep(300);
        if (attack != null) attack(guard, practice);
        else
        {
            using var p = StartLocker("lock", "--style", style, "--delay", delayMs.ToString());
            var limit = TimeSpan.FromMilliseconds(20_000 + (long)delayMs * files);
            var clock = Stopwatch.StartNew();
            while (!p.HasExited && !braked.IsSet && clock.Elapsed < limit) Thread.Sleep(5);
        }
        // A pause may have been decided just as the locker finished; give the restore a moment.
        if (guard.Paused.Count > 0) braked.Wait(5000); else Thread.Sleep(300);
        var begun = practice.LockTimes();
        // Pausing somebody else is a mistake, not a success, so only the locker counts here.
        var pause = log.Lines.FirstOrDefault(l => l.What == "paused" && l.Who!.StartsWith(LockerName))?.Utc;
        int before = pause is { } t ? begun.Count(b => b <= t) : begun.Count;
        guard.DropDoors();
        int intactPaused = practice.CountIntact();
        // We started these programs ourselves, so we may also end them.
        foreach (var q in guard.Paused) { q.End(); log.Add("ended", null, $"{q.Name} ({q.Pid})"); }
        if (guard.Paused.Count > 0) { Thread.Sleep(100); guard.PutThingsRight(); }
        guard.DropDoors();
        int end = practice.CountIntact(), asked = end;
        // Never paused: the safe copies are still there, and the user can ask for them.
        if (guard.Paused.Count == 0 && end < files) { guard.PutThingsRight(); guard.DropDoors(); asked = practice.CountIntact(); }
        return new(files, before, pause is { } u && begun.Count > 0 ? (u - begun[0]).TotalMilliseconds : null, intactPaused, end, asked,
            guard.Paused.Count, [.. guard.Verdicts], guard.Knocks, log.Lines, [.. practice.Items.Select(i => i.Name)], practice.Items.Sum(i => i.Size));
    }
}
