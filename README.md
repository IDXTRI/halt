# HALT

**H**alts **A** **L**ocking **T**hreat

A brake for programs that lock your files.

Ransomware encrypts your files one after another and then asks for money. HALT watches one folder on Windows. When a program starts locking files there, HALT finds out which program it is, pauses it, and puts the files back.

It is a normal program: no driver, no admin rights, no service. It works beside Windows Defender and does not touch its settings.

![The moment the program is stopped](docs/images/stopped.png)

## What it does, measured

Each test locks 160 made-up files at full speed. Without HALT, all 160 are locked in 126 ms.

| How the files are locked | Stopped | Files locked before the pause | Time to pause | Files back |
|---|---|---|---|---|
| Rewritten in place | 10 of 10 | 4 (4 to 16) | 52 ms (38 to 196) | all 160, every run |
| Locked copy, original deleted | 10 of 10 | 4 (4 to 10) | 53 ms (36 to 91) | all 160, every run |
| Start and end of each file left alone | 10 of 10 | 6 (6 to 6) | 58 ms (53 to 64) | all 160, every run |

Middle value first, lowest and highest in brackets. The counts come from the practice locker's own journal, not from the guard.

**Ordinary work: 0 false alarms in 18 runs.** Zipping, zipping and deleting the originals, replacing files with `.gz`, copying, saving photos again, changing text files, renaming, `git` commits and branch switches, and a `dotnet build`. Each ran twice: normally, and with the alarm already on.

**Harder cases**

| Case | Result |
|---|---|
| Two files a second | paused after 3 of 40 files |
| A new program for every file | paused after 3 of 80 files |
| Busy PC: all the ordinary jobs above run beside the attack, 80 files | paused in 176 of 176 runs, usually after 4 or 5 files, 25 at worst; slowest pause 726 ms; nobody else accused |
| A zip program reading the same files at the same time | the right program was paused in 20 of 20 runs: 14 times after 4 to 9 of 160 files, but 6 times late, after 65 to 111 |
| Locking slower than the alarm lasts | **not paused** (see below) |

Run it yourself: `halt-bench attack`, `halt-bench normal`, `halt-bench hard`, `halt-bench zip`, `halt-bench stress`. Raw results are in [docs/results](docs/results).

## What it misses

- **About 1 attack in 100 on a very busy PC.** A later test of this version, with other programs keeping the PC busy, missed 1 of 102 attacks, although the 176 runs above had none. After that miss, `restore` brought back 72 of 80 files. The cause is not known yet.
- **Very slow locking.** The alarm lasts two minutes after each locked file. A program that waits longer than that between files is reported but not paused. The safe copies are kept, so the files can still be restored: 10 of 10 in the test, which used a one-second alarm to stay short.
- **Some files are always reached first.** HALT reacts, it does not prevent. It needs three locked files before it pauses anything, and more when other programs are using the same files.
- **Programs running as administrator.** Windows does not let a normal program look into or pause them. Not tested.
- **Zip and Office files locked only in the middle.** Their contents already look like noise. If nothing else is locked, there is no alarm.
- **Files locked inside a normal archive.** Putting files in a password-protected zip and deleting them looks the same as tidying up.
- **Anything outside the watched folder**, and theft: HALT does not stop a program from copying your files.
- **Side effect:** while the alarm is on, renaming a folder inside the watched folder can fail with "Access is denied". It failed in the test.
- The safe copies take as much disk space as the watched folder.

This is a student project and has only been tested against its own practice locker, never against real ransomware. Keep real backups.

## How it finds the program

Windows tells you that a file changed, but not who changed it. Commercial tools use a driver for that. HALT uses doors:

1. A healthy file turns into noise. The alarm goes on.
2. HALT asks Windows for an *oplock* on the other files. Now anyone who opens one has to wait until HALT agrees.
3. While a program waits, it stands still inside the "open a file" call. That is visible from outside, so HALT sees who it is.
4. When the same program was at the door of the files that got locked, wrote enough data to have done it, and is clearly ahead of any other suspect, it is paused.

More in [docs/DESIGN.md](docs/DESIGN.md).

## Try it

You need Windows 11 and the .NET 10 SDK.

```powershell
dotnet build -c Release
```

```powershell
.\src\Halt\bin\Release\net10.0-windows\halt.exe demo
```

The demo makes its own files, locks them, stops the locker, and opens a page that replays the recording slowly.

To watch a folder and only be told:

```powershell
.\src\Halt\bin\Release\net10.0-windows\halt.exe watch D:\SomeFolder
```

Add `--pause` to let it pause programs. That option has been tested only on programs the tests started themselves, so try it on a folder of copies first.

## The practice locker

`halt-practice` is harmless on purpose. It has no option to choose a folder. It locks a file only if it made the file itself, the bytes are still the ones it made, the file is not a link, and Windows confirms its real path is inside the practice folder. The key is saved before the first file is locked, and `halt-practice undo` puts everything back.

## License

MIT
