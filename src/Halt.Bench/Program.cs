using System.Text.Json;
using Halt;
using Halt.Bench;
using Halt.Practice;

string work = Path.GetFullPath("work"), results = Path.GetFullPath(Path.Combine("docs", "results")), vault = Path.Combine(work, "vault");
Directory.CreateDirectory(results);
void Save(string name, object data) => File.WriteAllText(Path.Combine(results, name + ".json"), JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
object Row(string test, int run, PracticeRun.Result r) => new { test, run, files = r.Files, lockedBeforePause = r.LockedBeforePause, msToPause = r.MsToPause is { } m ? Math.Round(m, 1) : (double?)null, paused = r.Paused, intactWhilePaused = r.IntactWhilePaused, intactAtEnd = r.IntactAtEnd, intactAfterAsking = r.IntactAfterAsking, accused = r.Verdicts };
string Line(string test, PracticeRun.Result r) => $"{test,-22} locked before pause {r.LockedBeforePause,3}/{r.Files}  pause {(r.MsToPause is { } m ? $"{m,5:F0} ms" : "  never")}  intact at end {r.IntactAtEnd}/{r.Files}{(r.IntactAfterAsking > r.IntactAtEnd ? $" ({r.IntactAfterAsking} after asking)" : "")}  accused [{string.Join(",", r.Verdicts)}]";

switch (args.FirstOrDefault())
{
    case "job-photos": Normal.PhotoJob(args[1]); break;
    case "job-text": Normal.TextJob(args[1]); break;

    case "attack":
    {
        int runs = int.Parse(args.ElementAtOrDefault(1) ?? "10");
        var rows = new List<object>();
        var alone = PracticeFolder.Create(160);
        using (var l = PracticeRun.StartLocker("lock")) l.WaitForExit();
        var t = alone.LockTimes();
        double free = (t[^1] - t[0]).TotalMilliseconds;
        Console.WriteLine($"without the guard: {160 - alone.CountIntact()} of 160 files locked, first to last {free:F0} ms");
        rows.Add(new { test = "without the guard", files = 160, locked = 160 - alone.CountIntact(), msFirstToLast = Math.Round(free, 1) });
        foreach (var style in new[] { "inplace", "copy", "edges" })
        {
            var all = Enumerable.Range(1, runs).Select(i => { var r = PracticeRun.Run(vault, style: style); rows.Add(Row(style, i, r)); return r; }).ToList();
            string Middle(IEnumerable<double> v) { var o = v.Order().ToList(); return $"{(o[(o.Count - 1) / 2] + o[o.Count / 2]) / 2:F0} (lowest {o[0]:F0}, highest {o[^1]:F0})"; }
            var stopped = all.Where(r => r.MsToPause != null).ToList();
            Console.WriteLine($"{style}: stopped {stopped.Count} of {runs}; files locked before the pause, median {Middle(all.Select(r => (double)r.LockedBeforePause))}; ms to pause, median {Middle(stopped.Select(r => r.MsToPause!.Value))}; every file intact at the end in {all.Count(r => r.IntactAtEnd == r.Files)} of {runs}; intact while still paused, lowest {all.Min(r => r.IntactWhilePaused)}; wrong accusations {all.Sum(r => r.Verdicts.Count(v => v != "halt-practice.exe"))}");
        }
        Save("attack", rows);
        break;
    }

    case "trace": // one kind of attack, many times; prints the evidence whenever the locker was not stopped
        for (int i = 0; i < int.Parse(args[3]); i++)
        {
            string ev = ""; Guard? seen = null;
            var r = PracticeRun.Run(vault, 80, attack: (g, p) => { seen = g; using var l = PracticeRun.StartLocker("lock", "--style", args[1], "--delay", args[2]); while (!l.HasExited && !PracticeRun.Caught(g)) Thread.Sleep(2); Thread.Sleep(50); ev = g.Evidence(); });
            Console.WriteLine(Line(args[1] + " " + args[2] + " ms", r) + (r.Paused == 0 || r.MsToPause > 150 ? "\n     " + ev + $"\n     door limit reached {r.Lines.Count(l => l.What == "door-limit")} times, doors met {r.Knocks}" + "\n     " + string.Join(" | ", r.Lines.Where(l => l.What is not ("locked" or "restored" or "door-limit")).Select(l => $"{l.Ms:F0} {l.What} {l.File?.Split('\\')[^1]} {l.Who}")) : ""));
        }
        break;

    case "stress": // attacks while all the ordinary jobs, each with its own guard, run beside them
    {
        using var stop = new CancellationTokenSource();
        var beside = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "normal --no-save") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
                p.StandardOutput.ReadToEnd(); p.WaitForExit();
            }
        });
        Thread.Sleep(1500);
        var rows = new List<object>(); var clock = System.Diagnostics.Stopwatch.StartNew();
        var plans = new[] { ("inplace", 10), ("inplace", 0), ("copy", 0), ("edges", 0) };
        var all = new List<PracticeRun.Result>();
        for (int i = 0; clock.Elapsed.TotalSeconds < 40; i++)
        {
            var (style, delay) = plans[i % 4]; string ev = "";
            var r = PracticeRun.Run(vault, 80, attack: (g, p) => { using var l = PracticeRun.StartLocker("lock", "--style", style, "--delay", delay.ToString()); while (!l.HasExited && !PracticeRun.Caught(g)) Thread.Sleep(2); Thread.Sleep(50); ev = g.Evidence(); });
            all.Add(r); rows.Add(Row($"{style}, {delay} ms between files", i, r));
            if (r.MsToPause is null || r.IntactAtEnd < r.Files || r.Verdicts.Any(v => v != "halt-practice.exe")) Console.WriteLine(Line(style + " " + delay, r) + "\n     " + ev);
        }
        stop.Cancel(); beside.Wait();
        var ms = all.Where(r => r.MsToPause != null).Select(r => r.MsToPause!.Value).Order().ToList(); var n = all.Select(r => r.LockedBeforePause).Order().ToList();
        Console.WriteLine($"stress: stopped {ms.Count} of {all.Count}; all files back in {all.Count(r => r.IntactAtEnd == r.Files)}; wrong accusations {all.Sum(r => r.Verdicts.Count(v => v != "halt-practice.exe"))}; files locked before the pause median {n[n.Count / 2]}, highest {n[^1]} of 80; ms to pause median {ms[ms.Count / 2]:F0}, highest {ms[^1]:F0}");
        Save("stress", rows);
        break;
    }

    case "normal":
    {
        // Each job has its own folder and its own guard, so three can run side by side.
        var jobs = Normal.Jobs.SelectMany(j => new[] { (j, false), (j, true) }).ToList();
        var done = new Dictionary<string, Normal.Outcome>();
        Parallel.ForEach(jobs, new ParallelOptions { MaxDegreeOfParallelism = 3 }, x => { var o = Normal.Try(x.j, work, x.Item2); lock (done) done[x.j.Name + (x.Item2 ? " (alarm on)" : "")] = o; });
        foreach (var (k, o) in done.OrderBy(d => d.Key)) Console.WriteLine($"{k,-28} finished {o.Finished,-5} accused {o.Accused} paused {o.Paused} seen as locked {o.SeenAsLocked} doors met {o.Knocks,4} {o.Seconds,5:F1} s {o.Problem}");
        if (!args.Contains("--no-save")) Save("normal", done.OrderBy(d => d.Key).Select(d => new { test = d.Key, d.Value.What, d.Value.Finished, d.Value.Accused, d.Value.Paused, d.Value.SeenAsLocked, d.Value.Knocks }));
        break;
    }

    case "zip": // a zip tool reads the same files while they are being locked
    {
        var rows = new List<object>();
        for (int z = 1; z <= int.Parse(args.ElementAtOrDefault(1) ?? "20"); z++)
        {
            string ev = "";
            var r = PracticeRun.Run(vault, attack: (g, p) =>
        {
            var psi = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "tar.exe")) { WorkingDirectory = p.Files, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "-a", "-c", "-f", Path.Combine(work, "beside.zip"), "." }) psi.ArgumentList.Add(a);
            using var zip = System.Diagnostics.Process.Start(psi)!;
            using var locker = PracticeRun.StartLocker("lock");
            while (!locker.HasExited && !PracticeRun.Caught(g)) Thread.Sleep(5);
            ev = g.Evidence();
            zip.WaitForExit(10_000);
            });
            rows.Add(Row("zip at the same time", z, r)); Console.WriteLine(Line("zip at the same time", r) + (r.MsToPause is null || r.Verdicts.Any(v => v != "halt-practice.exe") ? "\n     " + ev : ""));
        }
        Save("zip", rows);
        break;
    }

    case "hard":
    {
        var rows = new List<object>();
        void Try(string name, Func<PracticeRun.Result> f) { var r = f(); rows.Add(Row(name, 1, r)); Console.WriteLine(Line(name, r)); }
        Try("two files a second", () => PracticeRun.Run(vault, 40, delayMs: 500));
        void OnePerFile(Guard g, PracticeFolder p)
        {
            foreach (var i in p.Items) { if (g.Paused.Count > 0) break; using var one = PracticeRun.StartLocker("lock", "--only", i.Index.ToString()); while (!one.WaitForExit(20)) if (g.Paused.Count > 0) return; }
        }
        Try("new program per file", () => PracticeRun.Run(vault, 80, attack: OnePerFile));
        // The same, while innocent programs are busy with files somewhere else.
        PracticeRun.Result Beside(Func<PracticeRun.Result> f)
        {
            using var stop = new CancellationTokenSource();
            var busy = new[] { "gzip-each", "git" }.Select(n => Task.Run(() => { while (!stop.IsCancellationRequested) Normal.Busy(n, Path.Combine(work, "busy-" + n)); })).ToArray();
            Thread.Sleep(500);
            var r = f(); stop.Cancel(); Task.WaitAll(busy); return r;
        }
        Try("per file, busy PC", () => Beside(() => PracticeRun.Run(vault, 80, attack: OnePerFile)));
        for (int i = 0; i < 3; i++) Try("full speed, busy PC", () => Beside(() => PracticeRun.Run(vault)));
        // The alarm normally lasts two minutes. Here it lasts one second, so "slower than the alarm" fits in a short test.
        Try("slower than the alarm", () => PracticeRun.Run(vault, 10, delayMs: 1600, options: new() { AlarmLasts = TimeSpan.FromSeconds(1) }));
        Save("hard", rows);
        break;
    }
    default: Console.WriteLine("halt-bench attack [runs] | normal | hard | zip [runs] | stress   (run from the project folder)"); break;
}
