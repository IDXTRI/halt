using Microsoft.Win32.SafeHandles;

namespace Makbah;

/// <summary>A program that has been paused. The handle is kept, so the pid can never point at something else later.</summary>
public sealed class PausedProgram(int pid, long created, string name, string? path, SafeProcessHandle handle) : IDisposable
{
    public int Pid => pid;
    public long Created => created;
    public string Name => name;
    public string? Path => path;
    public bool Ended { get; private set; }
    public bool Resumed { get; private set; }
    public void Resume() { if (!Ended && !Resumed) { Native.NtResumeProcess(handle); Resumed = true; } }
    public void End() { if (!Ended) { Native.TerminateProcess(handle, 1); Ended = true; } }
    public void Dispose() => handle.Dispose();
}

/// <summary>Decides which programs may be paused at all, and does the pausing.</summary>
public sealed class Brake(Func<Native.Proc, IReadOnlyDictionary<int, Native.Proc>, bool> mayPause)
{
    /// <summary>Only watch and tell; never pause anything. This is the default.</summary>
    public static Brake TellOnly => new((_, _) => false);

    /// <summary>Only programs started by the given program, directly or through others. Used by the demo and every test.</summary>
    public static Brake OnlyStartedBy(int pid) => new((p, all) => StartedBy(p, pid, all));

    /// <summary>Any ordinary program of this user.</summary>
    public static Brake OrdinaryPrograms => new((_, _) => true);

    static readonly HashSet<string> Never = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Registry", "smss.exe", "csrss.exe", "wininit.exe", "winlogon.exe", "services.exe", "lsass.exe", "lsaiso.exe",
        "svchost.exe", "dwm.exe", "explorer.exe", "sihost.exe", "fontdrvhost.exe", "ctfmon.exe", "taskhostw.exe", "RuntimeBroker.exe",
        "ShellExperienceHost.exe", "StartMenuExperienceHost.exe", "SearchIndexer.exe", "SearchProtocolHost.exe", "conhost.exe",
        "MsMpEng.exe", "NisSrv.exe", "SecurityHealthService.exe", "MpDefenderCoreService.exe", "audiodg.exe", "spoolsv.exe",
    };

    public static bool StartedBy(Native.Proc p, int ancestor, IReadOnlyDictionary<int, Native.Proc> all)
    {
        for (int i = 0; i < 32; i++)
        {
            // A parent must be older than its child. Otherwise the parent is gone and its number was reused.
            if (!all.TryGetValue(p.ParentPid, out var parent) || parent.Created > p.Created) return false;
            if (parent.Pid == ancestor) return true;
            p = parent;
        }
        return false;
    }

    /// <summary>Null when pausing is allowed, otherwise the reason it is not.</summary>
    public string? WhyNot(Native.Proc p, IReadOnlyDictionary<int, Native.Proc> all)
    {
        if (p.Pid <= 4 || Never.Contains(p.Name)) return "it is part of Windows";
        if (p.Pid == Environment.ProcessId) return "it is Makbah itself";
        if (all.TryGetValue(Environment.ProcessId, out var me) && StartedBy(me, p.Pid, all)) return "Makbah was started from it";
        return mayPause(p, all) ? null : "this run is not allowed to pause it";
    }

    public (PausedProgram? Paused, string? Problem) Pause(Native.Proc p, IReadOnlyDictionary<int, Native.Proc> all)
    {
        if (WhyNot(p, all) is { } why) return (null, why);
        var h = Native.OpenProcess(Native.ProcessSuspendResume | Native.ProcessTerminate | Native.ProcessQueryLimited | Native.ProcessQueryInformation, false, p.Pid);
        if (h.IsInvalid) { h.Dispose(); return (null, "Windows refused (it may be running as administrator)"); }
        if (Native.CreatedAt(h) != p.Created) { h.Dispose(); return (null, "it had already ended"); }
        if (Native.IsProcessCritical(h, out bool critical) && critical) { h.Dispose(); return (null, "it is part of Windows"); }
        if (Native.NtSuspendProcess(h) != 0) { h.Dispose(); return (null, "Windows refused to pause it"); }
        return (new PausedProgram(p.Pid, p.Created, p.Name, Native.ImagePath(h), h), null);
    }
}
