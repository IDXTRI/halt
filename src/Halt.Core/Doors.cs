using System.Collections.Concurrent;
using Microsoft.Win32.SafeHandles;

namespace Halt;

/// <summary>
/// "Doors" on files. Windows lets a program ask for an oplock: a promise that Windows will tell it, and wait,
/// before anyone else opens that file. While the other program waits, HALT can see who it is.
/// Doors exist only during an alarm, and every door opens by itself after a short limit.
/// </summary>
/// <param name="knock">Called while the visitor waits.</param>
/// <param name="passed">Called right after the visitor was let in, so the door can be put back without a gap.</param>
public sealed unsafe class Doors(Action<string> knock, Action<string>? passed = null) : IDisposable
{
    const uint RequestOplock = 0x00090240;
    const int Pending = 997;

    sealed class Door
    {
        public required string Path;
        public required SafeFileHandle File;
        public required ThreadPoolBoundHandle Port;
        public NativeOverlapped* Ov;
        public byte[] Io = new byte[40];
        public int Closed;
        public readonly ManualResetEventSlim Asked = new();
    }

    readonly ConcurrentDictionary<string, Door> _doors = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, (long At, int Times)> _again = new(StringComparer.OrdinalIgnoreCase);
    public int Count => _doors.Count;
    public bool Has(string path) => _doors.ContainsKey(path);

    /// <summary>Puts a door on a file. Windows also grants this when a program already has the file open, so it says nothing about use.</summary>
    public bool Put(string path)
    {
        if (_doors.ContainsKey(path)) return true;
        var file = Native.CreateFileW(path, Native.FileReadAttributes, 7, 0, 3, Native.FlagOverlapped | Native.FlagOpenLink, 0);
        if (file.IsInvalid) { file.Dispose(); return false; }
        var d = new Door { Path = path, File = file, Port = ThreadPoolBoundHandle.BindHandle(file) };
        // version 1, length 12, ask for read + handle + write caching, "this is a request"
        BitConverter.GetBytes((ushort)1).CopyTo(d.Io, 0); BitConverter.GetBytes((ushort)12).CopyTo(d.Io, 2);
        BitConverter.GetBytes(7).CopyTo(d.Io, 4); BitConverter.GetBytes(1).CopyTo(d.Io, 8);
        d.Ov = d.Port.AllocateNativeOverlapped((error, _, ov) => Answer(d, error, ov), null, d.Io);
        if (!_doors.TryAdd(path, d)) { Free(d); return true; }
        bool done; int err;
        try
        {
            fixed (byte* io = d.Io)
            {
                done = Native.DeviceIoControl(file, RequestOplock, io, 12, io + 12, 24, 0, d.Ov);
                err = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            }
        }
        catch (ObjectDisposedException) { Free(d); return false; } // removed by Clear before it was even asked for
        if (!done && err != Pending) { _doors.TryRemove(new(path, d)); Free(d); return false; }
        // A standing door stays pending (0x103) until somebody knocks. Anything else is a refusal or an instant knock.
        bool standing = !done && d.Ov->InternalLow == 0x103;
        d.Asked.Set();
        return standing;
    }

    static void Free(Door d) { d.Port.FreeNativeOverlapped(d.Ov); d.Port.Dispose(); d.File.Dispose(); }

    void Answer(Door d, uint error, NativeOverlapped* ov)
    {
        // Runs because somebody knocked, because Windows refused the door, or because we closed it ourselves.
        d.Asked.Wait();
        bool ours = error != 0 || Volatile.Read(ref d.Closed) == 1;
        try { if (!ours) knock(d.Path); }
        finally
        {
            _doors.TryRemove(new(d.Path, d));
            Interlocked.Exchange(ref d.Closed, 1);
            d.File.Dispose(); // closing the handle lets the waiting program through
            d.Port.FreeNativeOverlapped(ov);
            d.Port.Dispose();
        }
        if (ours || passed is null) return;
        LetThrough(d.Path);
        passed(d.Path);
        _again.AddOrUpdate(d.Path, _ => (Environment.TickCount64, 0), (_, a) => (Environment.TickCount64, a.Times));
    }

    /// <summary>
    /// Opening the door only wakes the visitor up. On a busy PC that takes a moment, and if the door is back before then,
    /// the same visitor meets it again, and again. So the first time the door goes back at once, without a gap;
    /// when it is met again right away, each round leaves a little more time.
    /// </summary>
    void LetThrough(string path)
    {
        int times = _again.TryGetValue(path, out var a) && Environment.TickCount64 - a.At < 250 ? a.Times + 1 : 0;
        _again[path] = (Environment.TickCount64, times);
        if (times > 0) Thread.Sleep(1 << Math.Min(times, 6)); // 2, 4, 8 ... 64 ms
    }

    public void Remove(string path) { if (_doors.TryRemove(path, out var d)) Close(d); }
    static void Close(Door d) { if (Interlocked.Exchange(ref d.Closed, 1) == 0) d.File.Dispose(); }
    public void Clear() { foreach (var p in _doors.Keys) Remove(p); }
    public void Dispose() => Clear();
}
