# Design

## Parts

| Part | Job |
|---|---|
| `Shape` | Looks at a file from the outside: its type, whether its ending fits that type, whether blocks of it are pure noise |
| `Vault` | Safe copies, made ahead of time and held open so other programs cannot change or delete them |
| `Doors` | Oplocks on files: a visitor waits until HALT lets it in |
| `Native` | The Windows calls, including "which threads are inside *open a file* right now" |
| `Guard` | Puts it together: notice, find out who, pause, restore |
| `Brake` | Decides which programs may be paused at all, and pauses them |
| `Report` | One HTML file that replays the recording |
| `Halt.Practice` | The harmless locker |
| `Halt.Bench` | Measures attacks, ordinary work and hard cases |

## What counts as locked

A file has to *lose* something and *become noise*. For example a text file whose bytes are now spread evenly, or a photo that no longer starts like a photo. A new file of noise together with a missing original also counts as one locked file. A `.zip` or `.gz` is noisy too, but it has a known type, so it does not count.

JPEG data has a rule that noise breaks at once: a `0xFF` byte is always escaped. That is how a photo locked only in the middle is noticed.

## Who did it

A program is accused only when all of this is true:

1. At least 3 files are locked.
2. It opened at least 2 of them while they were still unchanged, at most 5 seconds before they were locked. If any other program was seen at the doors, at least 5.
3. It was at 70% or more of the doors whose file got locked and whose visitor was seen, and at half of all locked files that had a door.
4. At least 70% of the files it opened got locked. A zip tool leaves files healthy behind it.
5. It has written at least half as much as was locked.
6. It is clearly ahead of every rival: seen at no fewer files, and later at 8 of 10 files they share. A program that only reads a file must have come before the one that locked it.

If a rule is not met, HALT waits for more evidence.

"Waiting at the door" means: a thread is inside the open call, it does not move over several looks while the door is shut, and it was not already standing there at an earlier door of another file.

Copies of the same program from the same parent count together. That is how a locker that starts a new process for every file is caught.

A door goes back at once after a visitor. If it is met again right away, the visitor may not have got through yet, so each round leaves a little more time: 2, 4, 8, up to 64 ms.

While a program waits, its previous files are judged first. It cannot run ahead of the guard.

## Pausing and restoring

`Brake` never pauses Windows' own programs, HALT, or the programs HALT was started from. By default it pauses nothing and only tells. The demo and all tests may pause only programs that they started themselves.

After the pause, every damaged file is restored and its hash is checked. Files that changed in the seconds around the attack are restored too. Nothing is thrown away: the changed versions go to `locked-copies`, in case the pause was a mistake. A file that the paused program still holds comes back after the program is ended.

## Safety limits

- A door opens by itself after 150 ms. If HALT crashes, Windows opens all of them.
- Doors exist only during an alarm.
- Whole drives, Windows folders, installed programs, the whole user folder and network folders are refused.
- If HALT itself is closed by force, a paused program stays paused.
