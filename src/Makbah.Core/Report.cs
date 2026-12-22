using System.Text.Json;

namespace Makbah;

/// <summary>Writes the page that shows what happened. One file, no network, no script from anywhere else.</summary>
public static class Report
{
    public sealed record Data(string Program, bool Practice, List<string> Files, double? MsToPause, int LockedBeforePause, int BackWhilePaused, int BackAtEnd, List<Step> Steps);
    public sealed record Step(double Ms, string What, int File);

    public static Data From(PracticeRun.Result r, string folder)
    {
        var index = r.Names.Select((n, i) => (n, i)).ToDictionary(x => Path.Combine(folder, x.n), x => x.i, StringComparer.OrdinalIgnoreCase);
        double first = r.Lines.FirstOrDefault(l => l.What == "locked")?.Ms ?? 0;
        // Count from the moment the first file was really locked, which is a little before the guard noticed it.
        double zero = r.MsToPause is { } p && r.Lines.FirstOrDefault(l => l.What == "paused") is { } at ? at.Ms - p : first;
        var steps = r.Lines.Where(l => l.Ms >= first && l.What is "locked" or "paused" or "restored" or "held" or "ended")
            .Select(l => new Step(Math.Round(l.Ms - zero, 2), l.What, l.File != null && index.TryGetValue(l.File, out int i) ? i : -1)).ToList();
        return new(r.Verdicts.FirstOrDefault() ?? "", true, r.Names, r.MsToPause, r.LockedBeforePause, r.IntactWhilePaused, r.IntactAtEnd, steps);
    }

    public static void Write(Data d, string path)
    {
        using var s = typeof(Report).Assembly.GetManifestResourceStream("report.html")!;
        string page = new StreamReader(s).ReadToEnd();
        // The default encoder escapes <, > and &, so a file name can never break out of the script block.
        File.WriteAllText(path, page.Replace("/*DATA*/null", JsonSerializer.Serialize(d, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })));
    }
}
