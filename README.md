# Makbah (مكبح)

A brake for programs that lock your files.

Ransomware encrypts your files one after another and then asks for money. Makbah watches one folder on Windows. When a program starts locking files there, Makbah finds out which program it is, pauses it, and puts the files back.

It is a normal program: no driver, no admin rights, no service. It works beside Windows Defender and does not touch its settings.

![The moment the program is stopped](docs/images/stopped.png)

## What it does, measured

Each test locks 160 made-up files at full speed. Without Makbah, all 160 are locked in 150 ms.

| How the files are locked | Stopped | Files locked before the pause | Time to pause | Files back |
|---|---|---|---|---|
| Rewritten in place | 10 of 10 | 12 (8 to 22) | 60 ms (42 to 88) | all 160, every run |
| Locked copy, original deleted | 10 of 10 | 10 (5 to 15) | 52 ms (46 to 82) | all 160, every run |
| Start and end of each file left alone | 10 of 10 | 11 (8 to 27) | 81 ms (66 to 124) | all 160, every run |

Middle value first, lowest and highest in brackets. Slower runs do happen: one later demo run reached 58 files in 203 ms before the pause, and all 160 still came back. The counts come from the practice locker's own journal, not from the guard.

**Ordinary work: 0 false alarms in 18 runs.** Zipping, zipping and deleting the originals, replacing files with `.gz`, copying, saving photos again, changing text files, renaming, `git` commits and branch switches, and a `dotnet build`. Each ran twice: normally, and with the alarm already on.

**Harder cases**

| Case | Result |
|---|---|
| Two files a second | paused after 3 of 40 files |
| A new program for every file | paused after 3 of 80 files |
| Full speed while `git` and `gzip` keep the PC busy | paused in 3 of 3 runs, after 11 to 15 of 160 files |
| A zip program reading the same files at the same time | the right program was paused, after 22 of 160 files |
| Locking slower than the alarm lasts | **not paused** (see below) |

Run it yourself: `makbah-bench attack`, `makbah-bench normal`, `makbah-bench hard`. Raw results are in [docs/results](docs/results).

## What it misses

- **Very slow locking.** The alarm lasts two minutes after each locked file. A program that waits longer than that between files is reported but not paused. The safe copies are kept, so the files can still be restored: 10 of 10 in the test, which used a one-second alarm to stay short.
- **Some files are always reached first.** Makbah reacts, it does not prevent. It needs three locked files before it pauses anything.
- **Programs running as administrator.** Windows does not let a normal program look into or pause them. Not tested.
- **Zip and Office files locked only in the middle.** Their contents already look like noise. If nothing else is locked, there is no alarm.
- **Files locked inside a normal archive.** Putting files in a password-protected zip and deleting them looks the same as tidying up.
- **Anything outside the watched folder**, and theft: Makbah does not stop a program from copying your files.
- **Side effect:** while the alarm is on, renaming a folder inside the watched folder can fail with "Access is denied". It failed in the test.
- The safe copies take as much disk space as the watched folder.

This is a student project and has only been tested against its own practice locker, never against real ransomware. Keep real backups.

## How it finds the program

Windows tells you that a file changed, but not who changed it. Commercial tools use a driver for that. Makbah uses doors:

1. A healthy file turns into noise. The alarm goes on.
2. Makbah asks Windows for an *oplock* on the other files. Now anyone who opens one has to wait until Makbah agrees.
3. While a program waits, it stands still inside the "open a file" call. That is visible from outside, so Makbah sees who it is.
4. When the same program was at the door of the files that got locked, and wrote enough data to have done it, it is paused.

More in [docs/DESIGN.md](docs/DESIGN.md).

## Try it

You need Windows 11 and the .NET 9 SDK.

```powershell
dotnet build -c Release
```

```powershell
.\src\Makbah\bin\Release\net9.0-windows\makbah.exe demo
```

The demo makes its own files, locks them, stops the locker, and opens a page that replays the recording slowly.

To watch a folder and only be told:

```powershell
.\src\Makbah\bin\Release\net9.0-windows\makbah.exe watch D:\SomeFolder
```

Add `--pause` to let it pause programs. That option has been tested only on programs the tests started themselves, so try it on a folder of copies first.

## The practice locker

`makbah-practice` is harmless on purpose. It has no option to choose a folder. It locks a file only if it made the file itself, the bytes are still the ones it made, the file is not a link, and Windows confirms its real path is inside the practice folder. The key is saved before the first file is locked, and `makbah-practice undo` puts everything back.

## License

MIT
