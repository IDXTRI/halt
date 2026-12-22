using Makbah.Practice;

// A harmless stand-in for ransomware. It works in one fixed folder, on files it made itself, and keeps the key.
string cmd = args.FirstOrDefault() ?? "help";
int Number(string name, int fallback, int max)
{
    int i = Array.IndexOf(args, name);
    return i < 0 ? fallback : Math.Clamp(int.Parse(args[i + 1]), 0, max);
}
try
{
    switch (cmd)
    {
        case "create":
            var made = PracticeFolder.Create(Number("--files", 160, 400));
            Console.WriteLine($"Made {made.Items.Count} made-up files in {made.Files}");
            return 0;
        case "lock":
            var folder = PracticeFolder.Open();
            int s = Array.IndexOf(args, "--style");
            var style = s < 0 ? LockStyle.InPlace : Enum.Parse<LockStyle>(args[s + 1], true);
            int delay = Number("--delay", 0, 600_000), only = Number("--only", -1, 399);
            foreach (var item in folder.Items.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (only >= 0 && item.Index != only) continue;
                folder.Lock(item, style);
                if (delay > 0) Thread.Sleep(delay);
            }
            Console.WriteLine("Finished locking the practice files. Undo with: makbah-practice undo");
            return 0;
        case "undo":
            var f = PracticeFolder.Open();
            int fixedUp = f.Undo();
            Console.WriteLine($"Put back {fixedUp} files. {f.CountIntact()} of {f.Items.Count} are exactly as they were made.");
            return f.CountIntact() == f.Items.Count ? 0 : 1;
        case "check":
            var c = PracticeFolder.Open();
            Console.WriteLine($"{c.CountIntact()} of {c.Items.Count} files are intact.");
            return 0;
        case "remove":
            PracticeFolder.Remove();
            Console.WriteLine("Practice folder removed.");
            return 0;
        default:
            Console.WriteLine($"""
                makbah-practice: locks made-up files so Makbah has something harmless to stop.

                  create [--files 160]                             make the practice folder
                  lock [--style inplace|copy|edges] [--delay ms]   lock the practice files
                  undo                                             put them all back
                  check                                            count the intact files
                  remove                                           delete the practice folder

                It only works in {PracticeFolder.FixedRoot}
                There is no option to choose another folder.
                """);
            return 0;
    }
}
catch (RefusedException e) { Console.Error.WriteLine("Refused: " + e.Message); return 2; }
