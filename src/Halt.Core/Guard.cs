using System.Collections.Concurrent;
using System.Diagnostics;

namespace Halt;

public sealed record GuardOptions
{
    /// <summary>Locked files needed before anything is paused.</summary>
    public int LockedNeeded { get; init; } = 3;
    /// <summary>Of those, how many the same program must have been seen opening just before they were locked.</summary>
    public int WitnessedNeeded { get; init; } = 2;
    /// <summary>The same, when other programs were seen at the doors too.</summary>
    public int WitnessedWhenBusy { get; init; } = 5;
    /// <summary>How long an alarm lasts after the last locked file. Slower locking than this is only reported.</summary>
    public TimeSpan AlarmLasts { get; init; } = TimeSpan.FromMinutes(2);
    /// <summary>The longest a program may wait at a door.</summary>
    public TimeSpan DoorLimit { get; init; } = TimeSpan.FromMilliseconds(150);
    /// <summary>A changed file must be quiet this long before its new version becomes the safe copy.</summary>
    public TimeSpan Settle { get; init; } = TimeSpan.FromSeconds(1);
    public int MaxFiles { get; init; } = 4000;
    public long MaxBytes { get; init; } = 2L << 30;
}

/// <summary>
/// Watches one folder. Steps: notice a healthy file turning into noise, put doors on the remaining files,
/// see which program knocks, and when the same program is tied to enough locked files, pause it and restore.
/// </summary>
public sealed class Guard : IDisposable
{
    sealed record Who(int Pid, long Created);
    sealed class Visit(string path, Who who, string group)
    {
        public readonly string Path = path; public readonly Who Who = who; public readonly string Group = group;
        public readonly long At = Environment.TickCount64;
        public volatile bool Locked;
    }

    readonly GuardOptions _o;
    readonly Brake _brake;
    readonly FileSystemWatcher _watcher;
    readonly BlockingCollection<Action> _work = [];
    readonly ConcurrentDictionary<string, long> _settling = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, long> _missing = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, long> _strangers = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _locked = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _hadDoor = new(StringComparer.OrdinalIgnoreCase); // healthy files that got a door during this alarm
    const long Recent = 5000; // a visit this many ms before a file was locked may be the reason
    readonly List<Visit> _visits = [];
    readonly Dictionary<Who, ulong> _writtenAtFirstVisit = [];
    readonly HashSet<string> _guiltyGroups = [];
    readonly HashSet<Who> _refusedOnce = [];
    readonly HashSet<Who> _forgiven = [];
    readonly List<PausedProgram> _paused = [];
    readonly HashSet<string> _waitingForRelease = new(StringComparer.OrdinalIgnoreCase);
    readonly Lock _gate = new();
    readonly Doors _doors;
    readonly Timer _tick;
    readonly Thread[] _workers;
    long _alarmUntil;
    DateTime _trouble = DateTime.MaxValue; // two seconds before the first locked file of this alarm
    int _everLocked, _restored;
    volatile bool _stopped;

    public string Folder { get; }
    public Vault Vault { get; }
    public RunLog Log { get; }
    /// <summary>Raised on a worker thread each time a program is paused and the files are back.</summary>
    public event Action<PausedProgram>? Braked;

    public IReadOnlyList<PausedProgram> Paused { get { lock (_gate) return [.. _paused]; } }
    public int LockedSeen { get { lock (_gate) return _everLocked; } }
    public int Restored { get { lock (_gate) return _restored; } }
    /// <summary>Damaged files that the paused program still holds open. They come back once it has ended.</summary>
    public int StillHeld { get { lock (_gate) return _waitingForRelease.Count; } }
    /// <summary>Files that look locked right now and have not been put back.</summary>
    public int Outstanding { get { lock (_gate) return _locked.Count + _waitingForRelease.Count(p => !_locked.Contains(p)); } }
    /// <summary>Every program the guard judged guilty, even if it was not allowed to pause it.</summary>
    public ConcurrentQueue<string> Verdicts { get; } = new();
    public bool AlarmOn => Environment.TickCount64 < Volatile.Read(ref _alarmUntil);
    public int Knocks;

    /// <summary>The evidence so far, per program: files it opened that were then locked, and files it left healthy.</summary>
    public string Evidence()
    {
        lock (_gate)
            return $"{_locked.Count} locked, {_missing.Count} missing, {_strangers.Count} unknown new files; " + string.Join("; ", _visits.GroupBy(v => v.Group).Select(g =>
                $"{g.Key}: {g.Where(v => v.Locked).Select(v => v.Path).Distinct().Count()} locked of {g.Select(v => v.Path).Distinct().Count()} opened"));
    }

    /// <summary>Takes all doors away, for example before counting files.</summary>
    public void DropDoors() => _doors.Clear();

    /// <summary>For tests: behave as if a file had just been locked, so ordinary programs meet the doors.</summary>
    public void RaiseAlarmForTest()
    {
        Volatile.Write(ref _alarmUntil, Environment.TickCount64 + (long)_o.AlarmLasts.TotalMilliseconds);
        if (Vault.Entries.FirstOrDefault() is { } any) PutDoors(any.Path);
    }

    public Guard(string folder, string vault, Brake brake, GuardOptions? options = null, RunLog? log = null)
    {
        _o = options ?? new(); _brake = brake; Log = log ?? new();
        Folder = WatchRules.Check(folder, vault, _o.MaxFiles, _o.MaxBytes);
        Vault = new Vault(vault);
        _doors = new Doors(Knock, path => PutBack(path, 0));
        Native.timeBeginPeriod(1); // otherwise a 1 ms wait takes about 15 ms
        foreach (var f in WatchRules.Files(Folder)) Vault.Capture(f.FullName);
        _watcher = new FileSystemWatcher(Folder) { IncludeSubdirectories = true, InternalBufferSize = 64 << 10, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size };
        _watcher.Created += (_, e) => Queue(() => Look(e.FullPath));
        _watcher.Changed += (_, e) => Queue(() => Look(e.FullPath));
        _watcher.Deleted += (_, e) => Queue(() => Gone(e.FullPath));
        _watcher.Renamed += (_, e) => Queue(() => Renamed(e.OldFullPath, e.FullPath));
        _watcher.Error += (_, _) => { Log.Add("events-lost"); Queue(LookAtEverything); };
        _workers = [.. Enumerable.Range(0, 4).Select(i => new Thread(Work) { IsBackground = true, Name = $"halt-{i}" })];
        foreach (var t in _workers) t.Start();
        _watcher.EnableRaisingEvents = true;
        _tick = new Timer(_ => Tick(), null, 200, 200);
        Log.Add("watching");
    }

    void Queue(Action a) { try { _work.Add(a); } catch (InvalidOperationException) { } }
    void Work()
    {
        foreach (var a in _work.GetConsumingEnumerable())
            try { a(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Add("problem", null, e.Message); }
    }

    // ---- noticing ----

    /// <summary>Reads the file as it is now. Null means missing or a folder.</summary>
    static Shape? Peek(string path)
    {
        for (int i = 0; ; i++)
        {
            try { using var f = Vault.OpenShared(path); return Shape.Read(f); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (IOException) when (i < 40) { Thread.Sleep(2); } // somebody holds it without sharing; try again
            catch (IOException) { return null; }
        }
    }

    void Look(string path)
    {
        if (_stopped || Directory.Exists(path)) return;
        lock (_gate) if (_locked.Contains(path)) return;
        _doors.Remove(path); // our own reading must not wait at our own door
        var now = Peek(path);
        if (now is null) return;
        var was = Vault.Get(path);
        if (was is null)
        {
            if (!now.IsNoise) { _settling[path] = Environment.TickCount64; return; }
            lock (_gate) { _strangers[path] = Environment.TickCount64; Pair(); }
            Judge();
            return;
        }
        lock (_gate) _missing.Remove(path);
        if (was.Shape.TurnedInto(now, finished: false)) { MarkLocked(path, null); Judge(); return; }
        _settling[path] = Environment.TickCount64;
        if (AlarmOn) PutBack(path, 0);
    }

    void Gone(string path)
    {
        _settling.TryRemove(path, out _);
        if (File.Exists(path)) return;
        lock (_gate)
        {
            _strangers.Remove(path);
            if (Vault.Get(path) is null || _locked.Contains(path)) return;
            _missing[path] = Environment.TickCount64;
            Pair();
        }
        Judge();
    }

    void Renamed(string from, string to)
    {
        if (Directory.Exists(to)) { foreach (var e in Vault.Entries.Where(e => WatchRules.Inside(e.Path, from))) Vault.Move(e.Path, to + e.Path[from.Length..]); return; }
        var was = Vault.Get(from);
        if (was != null && Vault.Get(to) is null && !File.Exists(from) && Vault.SameContent(to, was.Sha)) { Vault.Move(from, to); return; }
        Gone(from);
        Look(to);
    }

    void LookAtEverything()
    {
        foreach (var e in Vault.Entries) { if (!File.Exists(e.Path)) Gone(e.Path); else if (File.GetLastWriteTimeUtc(e.Path) != e.Modified) Look(e.Path); }
        foreach (var f in WatchRules.Files(Folder)) if (Vault.Get(f.FullName) is null) Look(f.FullName);
    }

    /// <summary>Original gone and a new file of pure noise: together they are one locked file.</summary>
    void Pair()
    {
        long old = Environment.TickCount64 - (long)_o.AlarmLasts.TotalMilliseconds;
        foreach (var gone in _missing.Where(m => m.Value > old).Select(m => m.Key).ToList())
        {
            string? match = _strangers.Keys.FirstOrDefault(s => Path.GetFileName(s).StartsWith(Path.GetFileNameWithoutExtension(gone), StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(s) == Path.GetDirectoryName(gone));
            match ??= _strangers.FirstOrDefault(s => s.Value > old && !Vault.Entries.Any(e => _missing.ContainsKey(e.Path) && Path.GetFileName(s.Key).StartsWith(Path.GetFileNameWithoutExtension(e.Path), StringComparison.OrdinalIgnoreCase))).Key;
            if (match is null) continue;
            _strangers.Remove(match); _missing.Remove(gone);
            MarkLocked(gone, match);
        }
    }

    readonly HashSet<string> _lockedCopies = new(StringComparer.OrdinalIgnoreCase);

    void MarkLocked(string path, string? copy)
    {
        bool first;
        lock (_gate)
        {
            if (!_locked.Add(path)) return;
            _everLocked++;
            if (copy != null) _lockedCopies.Add(copy);
            // Everyone who opened it just before is a candidate. The antivirus or a bystander may well have come last,
            // so the last visitor gets no special weight; the rules in Judge tell them apart.
            foreach (var v in _visits) if (v.At > Environment.TickCount64 - Recent && v.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) v.Locked = true;
            first = !AlarmOn;
            if (first) _trouble = DateTime.UtcNow.AddSeconds(-2);
            Volatile.Write(ref _alarmUntil, Environment.TickCount64 + (long)_o.AlarmLasts.TotalMilliseconds);
        }
        _settling.TryRemove(path, out _);
        Log.Add("locked", path);
        if (first) { Log.Add("alarm"); Queue(() => PutDoors(path)); }
    }

    // ---- finding out who ----

    /// <summary>Doors on every healthy file, starting next to the file that was just locked.</summary>
    void PutDoors(string near)
    {
        string dir = Path.GetDirectoryName(near)!;
        var order = Vault.Entries.Select(e => e.Path)
            .OrderBy(p => !p.StartsWith(dir, StringComparison.OrdinalIgnoreCase))
            .ThenBy(p => string.Compare(p, near, StringComparison.OrdinalIgnoreCase) < 0)
            .ThenBy(p => p, StringComparer.OrdinalIgnoreCase);
        int n = 0;
        foreach (var p in order)
        {
            if (!AlarmOn || _stopped) return;
            lock (_gate) if (_locked.Contains(p) || _missing.ContainsKey(p)) continue;
            if (PutDoor(p)) n++; else PutBack(p, 0);
        }
        Log.Add("doors", null, n.ToString());
    }

    bool PutDoor(string path)
    {
        if (!_doors.Put(path)) return false;
        if (Unchanged(path)) lock (_gate) _hadDoor.Add(path);
        return true;
    }

    /// <summary>Somebody is waiting to open this file. Runs before they get in.</summary>
    void Knock(string path)
    {
        if (_stopped || !AlarmOn) return;
        var clock = Stopwatch.StartNew();
        Interlocked.Increment(ref Knocks);
        // Whoever opens a file after it was changed is not the one who changed it. Checked while the door is still shut.
        if (!Unchanged(path)) return;
        var waiting = Visitors(path, out var all);
        lock (_gate)
        {
            foreach (var p in waiting)
            {
                var who = new Who(p.Pid, p.Created);
                _writtenAtFirstVisit.TryAdd(who, p.WriteBytes);
                // The file was unchanged when they knocked. If it is locked by now, this visit is the reason.
                var v = new Visit(path, who, $"{p.Name}|{p.ParentPid}") { Locked = _locked.Contains(path) };
                _visits.Add(v);
            }
        }
        // Hold this door until the visitor's previous files have been judged, so it cannot outrun us.
        foreach (var p in waiting)
        {
            var who = new Who(p.Pid, p.Created);
            while (true)
            {
                if (clock.Elapsed > _o.DoorLimit) { Log.Add("door-limit", path); break; }
                List<string> open;
                lock (_gate) open = [.. _visits.Where(v => v.Group == $"{p.Name}|{p.ParentPid}" && !v.Locked && v.Path != path).TakeLast(3).Select(v => v.Path)];
                if (open.All(f => Settled(f))) break;
                Thread.Sleep(1);
            }
            Judge(p, all);
        }
    }

    readonly Dictionary<long, (uint Switches, string Path)> _stoodAt = [];

    /// <summary>Has not moved since an earlier door on another file. Meeting the same door twice is normal on a busy PC.</summary>
    bool StoodElsewhere(Native.Opener o, string path) => _stoodAt.TryGetValue(o.Thread, out var s) && s.Switches == o.Switches && !s.Path.Equals(path, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Which programs are waiting at the door that is shut right now? A thread inside "open a file" is not enough:
    /// it must stand still while we hold the door, and it must not have been standing there since before this door.
    /// </summary>
    List<Native.Proc> Visitors(string path, out Dictionary<int, Native.Proc> all)
    {
        List<Native.Opener> standing = [], now = [];
        var clock = Stopwatch.StartNew();
        Native.Processes(standing);
        // Look at least three times, and keep looking while more than one program is standing still.
        // Bystanders move on; the real visitor cannot move until we open the door. One look takes about a millisecond.
        for (int look = 2; ; look++)
        {
            all = Native.Processes(now).ToDictionary(p => p.Pid);
            standing.RemoveAll(o => !now.Any(n => n.Thread == o.Thread && n.Switches == o.Switches));
            int programs;
            lock (_gate) programs = standing.Where(o => !StoodElsewhere(o, path)).Select(o => o.Program.Pid).Distinct().Count();
            if (programs == 0 || look >= 3 && programs == 1 || clock.ElapsedMilliseconds > 20) break;
        }
        lock (_gate)
        {
            var still = standing;
            var fresh = still.Where(o => !StoodElsewhere(o, path)).ToList();
            // Somebody who has not moved since an earlier door was never waiting for us. Take back what we noted about them.
            foreach (var o in still.Except(fresh)) _visits.RemoveAll(v => v.Who.Pid == o.Program.Pid && v.Who.Created == o.Program.Created && !fresh.Any(f => f.Program.Pid == v.Who.Pid));
            foreach (var o in fresh) _stoodAt[o.Thread] = (o.Switches, path);
            var programs = fresh.Select(o => o.Program).DistinctBy(p => p.Pid).ToList();
            return programs;
        }
    }

    /// <summary>Same size and time as the safe copy. Reads only the file's label, so it never knocks on a door.</summary>
    bool Unchanged(string path) => Vault.Get(path) is { } was && new FileInfo(path) is { Exists: true } f && f.Length == was.Shape.Size && f.LastWriteTimeUtc == was.Modified;

    /// <summary>Has this earlier file been dealt with? Unchanged files are; changed ones are looked at now.</summary>
    bool Settled(string path)
    {
        var was = Vault.Get(path);
        if (was is null) return true;
        var f = new FileInfo(path);
        // Gone: settled once the news has arrived. Deleting files is not suspicious by itself.
        if (!f.Exists) { lock (_gate) return _locked.Contains(path) || _missing.ContainsKey(path); }
        if (f.Length == was.Shape.Size && f.LastWriteTimeUtc == was.Modified) return true;
        _doors.Remove(path); // do not knock on our own door
        var now = Peek(path);
        if (now is null) return false;
        bool finished = !was.Shape.TurnedInto(now, false) && was.Shape.TurnedInto(now, true) && Finished(path);
        if (was.Shape.TurnedInto(now, finished)) MarkLocked(path, null);
        return true;
    }

    /// <summary>True when no other program has the file open, so its ending can be trusted.</summary>
    static bool Finished(string path) => Native.InUse(path) == false;

    void PutBack(string path, int tries)
    {
        if (!AlarmOn || _stopped) return;
        lock (_gate) if (_locked.Contains(path) || _missing.ContainsKey(path)) return;
        // A door belongs on a healthy file only. If this one changed, the change is being looked at already.
        if (!Unchanged(path)) return;
        if (PutDoor(path) || tries > 20) return;
        Task.Delay(10).ContinueWith(_ => Queue(() => PutBack(path, tries + 1)));
    }

    void Judge()
    {
        bool worth;
        lock (_gate) worth = _locked.Count >= _o.LockedNeeded && _visits.Count(v => v.Locked) >= _o.WitnessedNeeded;
        if (!worth) return;
        var list = Native.Processes();
        var all = list.ToDictionary(p => p.Pid);
        List<Who> seen;
        lock (_gate) seen = [.. _visits.Where(v => v.Locked).Select(v => v.Who).Distinct()];
        foreach (var w in seen) if (all.TryGetValue(w.Pid, out var p) && p.Created == w.Created) Judge(p, all);
    }

    /// <summary>Is this program tied to the locked files strongly enough? If so, stop it.</summary>
    void Judge(Native.Proc p, IReadOnlyDictionary<int, Native.Proc> all)
    {
        var who = new Who(p.Pid, p.Created);
        string group = $"{p.Name}|{p.ParentPid}";
        lock (_gate)
        {
            if (_paused.Any(x => x.Pid == p.Pid && !x.Resumed && !x.Ended) || _refusedOnce.Contains(who) || _forgiven.Contains(who)) return;
            if (!_guiltyGroups.Contains(group))
            {
                if (_locked.Count < _o.LockedNeeded) return;
                // Copies of the same program from the same parent count together.
                // Many visits to one file are still one file.
                var mine = _visits.Where(v => v.Group == group).GroupBy(v => v.Path, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.FirstOrDefault(v => v.Locked) ?? g.Last()).ToList();
                int locked = mine.Count(v => v.Locked), others = mine.Count(v => !v.Locked && Unchanged(v.Path)); // changed in a way we cannot read: counts neither way
                if (locked < _o.WitnessedNeeded) return;
                // A program that mostly just reads (a zip tool, say) leaves files healthy behind it. The file it waits for now does not count yet.
                if (locked < 0.7 * (locked + Math.Max(0, others - 1))) return;
                // The culprit was at nearly every door whose file was locked. A busy bystander was only at some, by chance.
                var seen = _visits.Where(v => _locked.Contains(v.Path)).ToLookup(v => v.Group, v => v.Path, StringComparer.OrdinalIgnoreCase);
                int doored = seen.SelectMany(g => g).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                if (locked < 0.7 * doored) return;
                // The antivirus can use up a door, so some visits go unseen. But the culprit was seen at half of these files at least.
                if (locked < 0.5 * _hadDoor.Count(_locked.Contains)) return;
                // Two sightings are enough on a quiet PC. If any other program was seen as well, chance could explain that few.
                if (locked < _o.WitnessedWhenBusy && seen.Any(g => g.Key != group)) return;
                if (!WroteEnough(mine, all)) return;
                // Is another program tied to these files almost as strongly, and could it be the real one? Then wait for more evidence.
                foreach (var rival in seen.Where(g => g.Key != group && g.Distinct(StringComparer.OrdinalIgnoreCase).Count() > locked / 2))
                    if (CouldBeInstead(group, rival.Key) && WroteEnough([.. _visits.Where(v => v.Group == rival.Key)], all)) return;
                _guiltyGroups.Add(group);
                Verdicts.Enqueue(p.Name);
            }
            var (paused, problem) = _brake.Pause(p, all);
            if (paused is null)
            {
                _refusedOnce.Add(who);
                Log.Add("not-paused", null, $"{p.Name} ({p.Pid}): {problem}");
                return;
            }
            _paused.Add(paused);
            Log.Add("paused", null, $"{p.Name} ({p.Pid})");
            Queue(() => { PutThingsRight(); Braked?.Invoke(paused); });
        }
    }

    /// <summary>
    /// Two programs opened the same files. One that only read them, such as a zip tool, must have come before the one
    /// that locked them. The accused is clearly ahead only if it was seen at no fewer files than the rival and came later
    /// at 8 of 10 files they share. Otherwise the rival could be the real one.
    /// </summary>
    bool CouldBeInstead(string accused, string rival)
    {
        Dictionary<string, int> Last(string group) => _visits.Select((v, i) => (v, i)).Where(x => x.v.Group == group && x.v.Locked)
            .GroupBy(x => x.v.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Max(x => x.i), StringComparer.OrdinalIgnoreCase);
        var a = Last(accused); var r = Last(rival);
        if (a.Count < r.Count) return true;
        var both = a.Keys.Where(r.ContainsKey).ToList();
        return both.Count(f => a[f] > r[f]) < 0.8 * both.Count;
    }

    /// <summary>
    /// Has this program written at least half as much as was locked behind it? Someone who only reads cannot be the one.
    /// For copies that have already ended Windows no longer knows, so those get the benefit of the evidence, not of the doubt.
    /// </summary>
    bool WroteEnough(List<Visit> visits, IReadOnlyDictionary<int, Native.Proc> all)
    {
        long size = 0; ulong wrote = 0;
        foreach (var by in visits.GroupBy(v => v.Who))
        {
            if (!all.TryGetValue(by.Key.Pid, out var p) || p.Created != by.Key.Created) continue;
            size += by.Where(v => v.Locked).Select(v => v.Path).Distinct(StringComparer.OrdinalIgnoreCase).Sum(f => Vault.Get(f)?.Shape.Size ?? 0);
            wrote += p.WriteBytes - _writtenAtFirstVisit.GetValueOrDefault(by.Key, p.WriteBytes);
        }
        return wrote >= (ulong)(size / 2);
    }

    // ---- putting things right ----

    /// <summary>Restores every damaged file. Safe to call again, for example after the paused program has ended.</summary>
    public void PutThingsRight()
    {
        _doors.Clear();
        List<string> damaged; List<string> copies;
        lock (_gate)
        {
            var guilty = _visits.Where(v => _guiltyGroups.Contains(v.Group)).Select(v => v.Path);
            damaged = [.. _locked.Concat(guilty).Concat(_waitingForRelease).Distinct(StringComparer.OrdinalIgnoreCase)];
            // Anything else that changed since the trouble began goes back too. Its changed version is kept aside,
            // so a real edit made in those seconds is not lost.
            var changed = Vault.Entries.Where(e => new FileInfo(e.Path) is { Exists: true } f && f.LastWriteTimeUtc != e.Modified && f.LastWriteTimeUtc >= _trouble).Select(e => e.Path);
            damaged = [.. damaged.Concat(_guiltyGroups.Count > 0 ? changed : []).Distinct(StringComparer.OrdinalIgnoreCase)];
            copies = [.. _lockedCopies.Concat(_strangers.Keys)];
        }
        foreach (var path in damaged)
        {
            if (Vault.Get(path) is not { } e) continue;
            bool wrong = !Vault.SameContent(path, e.Sha);
            if (wrong && !Vault.Restore(e))
            {
                lock (_gate) if (_waitingForRelease.Add(path)) Log.Add("held", path);
                continue;
            }
            lock (_gate)
            {
                _waitingForRelease.Remove(path); _locked.Remove(path); _missing.Remove(path);
                if (wrong) { _restored++; Log.Add("restored", path); }
            }
        }
        foreach (var c in copies)
            if (!File.Exists(c) || Vault.Keep(c, move: true)) lock (_gate) { _lockedCopies.Remove(c); _strangers.Remove(c); }
        lock (_gate) if (_waitingForRelease.Count == 0) Log.Add("calm");
        // Other copies of the same program may still be running, so stay alert for a while.
        if (AlarmOn && Vault.Entries.FirstOrDefault() is { } any) PutDoors(any.Path);
    }

    /// <summary>The user says the paused program is fine: let it go on and stop accusing it.</summary>
    public void Forgive(PausedProgram p)
    {
        lock (_gate) { _forgiven.Add(new Who(p.Pid, p.Created)); _guiltyGroups.Clear(); _visits.Clear(); _hadDoor.Clear(); _locked.Clear(); }
        Volatile.Write(ref _alarmUntil, 0);
        _doors.Clear();
        p.Resume();
        Log.Add("resumed", null, $"{p.Name} ({p.Pid})");
    }

    void Tick()
    {
        if (_stopped) return;
        long now = Environment.TickCount64;
        if (AlarmOn) return; // no new safe copies while something looks wrong
        bool ended;
        lock (_gate)
        {
            ended = _alarmUntil != 0;
            if (ended)
            {
                _alarmUntil = 0;
                _visits.Clear(); _hadDoor.Clear(); _writtenAtFirstVisit.Clear();
                Log.Add("alarm-over");
            }
        }
        if (ended) _doors.Clear();
        foreach (var (path, since) in _settling)
        {
            if (now - since < _o.Settle.TotalMilliseconds) continue;
            _settling.TryRemove(path, out _);
            Queue(() =>
            {
                if (AlarmOn || !File.Exists(path)) return;
                var was = Vault.Get(path); var shape = Peek(path);
                if (was != null && shape != null && was.Shape.TurnedInto(shape, finished: true)) { MarkLocked(path, null); return; }
                if (!Vault.Capture(path)) _settling.TryAdd(path, Environment.TickCount64);
            });
        }
        lock (_gate)
        {
            // Files the user really deleted: keep the copy for ten minutes, then let it go.
            foreach (var m in _missing.Where(m => now - m.Value > 600_000).Select(m => m.Key).ToList()) { _missing.Remove(m); Vault.Forget(m); }
            foreach (var s in _strangers.Where(s => now - s.Value > 600_000).Select(s => s.Key).ToList()) _strangers.Remove(s);
        }
    }

    public void Dispose()
    {
        _stopped = true;
        _watcher.Dispose(); _tick.Dispose(); _doors.Dispose();
        _work.CompleteAdding();
        foreach (var t in _workers) if (t != Thread.CurrentThread) t.Join(2000);
        foreach (var p in Paused) p.Dispose(); // a paused program stays paused; the caller decides before this point
        Vault.Dispose();
        Native.timeEndPeriod(1);
    }
}
