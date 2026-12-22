using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Makbah;

/// <summary>The few Windows calls Makbah needs. All of them work for a normal, non-admin program.</summary>
public static unsafe class Native
{
    public const uint ProcessQueryInformation = 0x0400, ProcessSuspendResume = 0x0800, ProcessTerminate = 0x0001, ProcessQueryLimited = 0x1000;
    public const uint FileReadAttributes = 0x80, FlagOverlapped = 0x40000000, FlagOpenLink = 0x00200000, FlagFolder = 0x02000000;
    const int LengthMismatch = unchecked((int)0xC0000004);

    [DllImport("ntdll")] static extern int NtQuerySystemInformation(int cls, byte* buf, int len, out int needed);
    [DllImport("ntdll")] static extern int NtQueryInformationThread(nint h, int cls, byte* buf, int len, nint returned);
    [DllImport("ntdll")] public static extern int NtSuspendProcess(SafeProcessHandle h);
    [DllImport("ntdll")] public static extern int NtResumeProcess(SafeProcessHandle h);
    [DllImport("kernel32", SetLastError = true)] public static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32")] static extern nint OpenThread(uint access, bool inherit, int tid);
    [DllImport("winmm")] public static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm")] public static extern uint timeEndPeriod(uint ms);
    [DllImport("kernel32")] static extern bool CloseHandle(nint h);
    [DllImport("kernel32", SetLastError = true)] public static extern bool TerminateProcess(SafeProcessHandle h, uint code);
    [DllImport("kernel32", SetLastError = true)] public static extern bool IsProcessCritical(SafeProcessHandle h, out bool critical);
    [DllImport("kernel32", SetLastError = true)] static extern bool GetProcessTimes(SafeProcessHandle h, out long create, out long exit, out long kernel, out long user);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(SafeProcessHandle h, int flags, char* name, ref int size);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern int GetFinalPathNameByHandleW(SafeFileHandle h, char* path, int len, int flags);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] public static extern SafeFileHandle CreateFileW(string p, uint access, uint share, nint sa, uint mode, uint flags, nint t);
    [DllImport("kernel32", SetLastError = true)] public static extern bool DeviceIoControl(SafeFileHandle h, uint code, void* input, int inLen, void* output, int outLen, nint returned, NativeOverlapped* ov);
    [DllImport("kernel32")] static extern nint GetModuleHandleW([MarshalAs(UnmanagedType.LPWStr)] string n);
    [DllImport("kernel32")] static extern nint GetProcAddress(nint m, [MarshalAs(UnmanagedType.LPStr)] string n);

    /// <summary>One running program. Pid and Created together name it for certain; a pid alone can be reused.</summary>
    public sealed record Proc(int Pid, int ParentPid, long Created, string Name, ulong WriteBytes);

    /// <summary>A thread that is inside Windows' "open a file" call. Switches counts how often it has run; if that does not change, it has not moved.</summary>
    public readonly record struct Opener(Proc Program, long Thread, uint Switches);

    [ThreadStatic] static byte[]? _buf;

    // Windows gives each kernel call a number. Read the two "open a file" numbers from ntdll instead of guessing.
    static readonly int OpenCallA = CallNumber("NtCreateFile"), OpenCallB = CallNumber("NtOpenFile");
    static int CallNumber(string name)
    {
        byte* p = (byte*)GetProcAddress(GetModuleHandleW("ntdll"), name);
        if (p == null || p[3] != 0xB8) throw new PlatformNotSupportedException($"{name} does not look as expected on this Windows build.");
        return *(int*)(p + 4);
    }

    /// <summary>
    /// Every running program. With <paramref name="openers"/>, also collects the threads that are
    /// inside Windows' "open a file" call right now, which is how a program waiting at a door is found.
    /// </summary>
    public static List<Proc> Processes(List<Opener>? openers = null)
    {
        openers?.Clear();
        _buf ??= new byte[2 << 20];
        while (true)
        {
            fixed (byte* p = _buf)
            {
                int st = NtQuerySystemInformation(5, p, _buf.Length, out int need);
                if (st == LengthMismatch) { _buf = new byte[need + (256 << 10)]; continue; }
                if (st != 0) throw new InvalidOperationException($"process list failed: 0x{st:X8}");
                var list = new List<Proc>(400);
                for (byte* e = p; ;)
                {
                    int pid = (int)*(long*)(e + 80), threads = *(int*)(e + 4);
                    char* name = *(char**)(e + 64);
                    var proc = new Proc(pid, (int)*(long*)(e + 88), *(long*)(e + 32),
                        name == null ? "" : new string(name, 0, *(ushort*)(e + 56) / 2), *(ulong*)(e + 240));
                    list.Add(proc);
                    if (openers != null && pid > 4 && pid != Environment.ProcessId)
                        for (int i = 0; i < threads; i++)
                        {
                            byte* t = e + 256 + i * 80;
                            long tid = *(long*)(t + 48);
                            if (*(int*)(t + 68) == 5 && *(int*)(t + 72) == 0 && InsideOpen((int)tid)) openers.Add(new(proc, tid, *(uint*)(t + 64)));
                        }
                    uint next = *(uint*)e;
                    if (next == 0) return list;
                    e += next;
                }
            }
        }
    }

    static bool InsideOpen(int tid)
    {
        nint h = OpenThread(0x0048, false, tid); // query + get-context: what "last system call" needs
        if (h == 0) return false;
        byte* q = stackalloc byte[24];
        int st = NtQueryInformationThread(h, 21, q, 16, 0);
        if (st == LengthMismatch) st = NtQueryInformationThread(h, 21, q, 24, 0);
        CloseHandle(h);
        int call = *(ushort*)(q + 8);
        return st == 0 && (call == OpenCallA || call == OpenCallB);
    }

    /// <summary>The real location of a folder after following links, or null.</summary>
    public static string? RealFolder(string dir)
    {
        using var h = CreateFileW(dir, FileReadAttributes, 7, 0, 3, FlagFolder, 0);
        if (h.IsInvalid) return null;
        char* b = stackalloc char[2048];
        int n = GetFinalPathNameByHandleW(h, b, 2048, 0);
        if (n is <= 0 or >= 2048) return null;
        var s = new string(b, 0, n);
        s = s.StartsWith(@"\\?\UNC\") ? @"\\" + s[8..] : s.StartsWith(@"\\?\") ? s[4..] : s;
        return s.TrimEnd('\\');
    }

    [StructLayout(LayoutKind.Sequential)] struct IoStatus { public nint Status, Information; }
    [DllImport("ntdll")] static extern int NtQueryInformationFile(SafeFileHandle h, out IoStatus io, byte* buf, int len, int cls);

    /// <summary>Does any other program have this file open? Null when Windows will not say.</summary>
    public static bool? InUse(string path)
    {
        using var h = CreateFileW(path, FileReadAttributes, 7, 0, 3, FlagOpenLink, 0);
        if (h.IsInvalid) return null;
        byte* b = stackalloc byte[4096];
        if (NtQueryInformationFile(h, out _, b, 4096, 47) != 0) return null;
        uint n = *(uint*)b;
        for (uint i = 0; i < n; i++) if (*(long*)(b + 8 + 8 * i) != Environment.ProcessId) return true;
        return false;
    }

    public static long CreatedAt(SafeProcessHandle h) => GetProcessTimes(h, out long c, out _, out _, out _) ? c : 0;

    public static string? ImagePath(SafeProcessHandle h)
    {
        char* b = stackalloc char[1024]; int n = 1024;
        return QueryFullProcessImageNameW(h, 0, b, ref n) ? new string(b, 0, n) : null;
    }
}
