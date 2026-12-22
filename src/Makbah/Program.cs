using System.Diagnostics;
using Makbah;
using Makbah.Practice;

string? Option(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

try
{
    return args.FirstOrDefault() switch { "demo" => Demo(), "watch" when args.Length > 1 => Watch(args[1]), _ => Help() };
}
catch (Makbah.RefusedException e) { Console.Error.WriteLine("Refused: " + e.Message); return 2; }
catch (Makbah.Practice.RefusedException e) { Console.Error.WriteLine("Refused: " + e.Message); return 2; }

int Help()
{
    Console.WriteLine("""
        makbah: a brake for programs that lock your files.

          makbah demo                       a safe rehearsal with made-up files, then a page that shows it
               --report <file>              where to write the page (default: makbah-report.html here)
               --no-open                    do not open the page
          makbah watch <folder>             watch one folder and tell you when a program locks files in it
               --pause                      also pause that program and put the files back
               --vault <folder>             where the safe copies go

        Nothing is installed, nothing starts with Windows, and Windows Defender is not touched.
        """);
    return 0;
}

int Demo()
{
    string report = Path.GetFullPath(Option("--report") ?? "makbah-report.html");
    string vault = Path.Combine(Path.GetTempPath(), "makbah-demo-vault");
    Console.WriteLine("Making 160 made-up files, then locking them as fast as this PC can...");
    var r = PracticeRun.Run(vault);
    Report.Write(Report.From(r, Path.Combine(PracticeFolder.FixedRoot, "files")), report);
    Console.WriteLine(r.Paused > 0
        ? $"The locking program was paused after {r.MsToPause:F0} ms. It had reached {r.LockedBeforePause} of {r.Files} files. {r.IntactAtEnd} of {r.Files} are intact again."
        : $"It was NOT stopped. {r.IntactAtEnd} of {r.Files} files are intact.");
    PracticeFolder.Remove();
    Directory.Delete(vault, true);
    Console.WriteLine($"Page: {report}");
    if (!args.Contains("--no-open")) Process.Start(new ProcessStartInfo(report) { UseShellExecute = true });
    return r.IntactAtEnd == r.Files ? 0 : 1;
}

int Watch(string folder)
{
    bool pause = args.Contains("--pause");
    string vault = Option("--vault") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Makbah", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
    var log = new RunLog();
    log.Added += l =>
    {
        string? text = l.What switch
        {
            "locked" => $"looks locked: {l.File}",
            "alarm" => "Something is locking files. Finding out what.",
            "paused" => $"PAUSED {l.Who}. Type 'end' to close it for good, or 'resume' if it was fine.",
            "not-paused" => $"Found it, but left it running: {l.Who}. Type 'restore' once it has stopped.",
            "restored" => $"put back: {l.File}",
            "held" => $"still held by the paused program: {l.File}",
            "events-lost" => "Too many changes at once; checking every file.",
            "problem" => $"problem: {l.Who}",
            _ => null,
        };
        if (text != null) Console.WriteLine($"{DateTime.Now:HH:mm:ss}  {text}");
    };
    using var g = new Guard(folder, vault, pause ? Brake.OrdinaryPrograms : Brake.TellOnly, null, log);
    Console.WriteLine($"Watching {g.Folder} ({g.Vault.Entries.Count} files, {g.Vault.Bytes / 1048576.0:F1} MB of safe copies in {g.Vault.Folder}).");
    Console.WriteLine(pause ? "If a program locks files here, it will be paused." : "Only telling you. Add --pause to let it pause programs.");
    Console.WriteLine("Commands: end, resume, restore, quit");
    while (Console.ReadLine()?.Trim().ToLowerInvariant() is { } cmd)
    {
        var held = g.Paused.Where(p => !p.Ended && !p.Resumed).ToList();
        switch (cmd)
        {
            case "end": foreach (var p in held) { p.End(); Console.WriteLine($"Closed {p.Name}."); } Thread.Sleep(200); g.PutThingsRight(); break;
            case "resume": foreach (var p in held) g.Forgive(p); break;
            case "restore": g.PutThingsRight(); Console.WriteLine($"{g.Outstanding} files still need help."); break;
            case "quit" when held.Count > 0: Console.WriteLine("A program is still paused. Type 'end' or 'resume' first."); continue;
            case "quit": goto done;
            case "": break;
            default: Console.WriteLine("Commands: end, resume, restore, quit"); break;
        }
    }
done:
    if (g.Outstanding == 0) g.Vault.DeleteCopies();
    else Console.WriteLine($"{g.Outstanding} files still look locked. Their safe copies stay in {g.Vault.Folder}");
    return 0;
}
