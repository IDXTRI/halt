# Decisions

## 2026-12-22: what already exists

| Tool | What it does | Difference |
|---|---|---|
| [Controlled Folder Access](https://learn.microsoft.com/en-us/defender-endpoint/controlled-folder-access-overview) (Windows) | Only trusted programs may change protected folders | It decides by *who you are*, so new honest programs can be blocked until you allow them. HALT decides by *what you do*. The two work together |
| [ThreatDown rollback](https://www.threatdown.com/blog/faq-how-does-malwarebytes-ransomware-rollback-work/) (commercial) | A kernel driver copies each file before it changes | Stronger, but needs a driver. HALT copies ahead of time |
| [RansomWhere?](https://objective-see.org/products/ransomwhere.html) (macOS) | Pauses a program that quickly makes encrypted files, and asks the user | The closest relative. It is for macOS |
| [RansomWatch](https://github.com/RafWu/RansomWatch) | Detects ransomware on Windows with a minifilter driver | Needs a driver |
| [PurrsomWatch](https://github.com/buu-huu/purrsom-watch) | Watches decoy files, without a driver | Its page does not say how it finds the program |

This was a quick look at web pages, not a test of these products. HALT does not replace any of them. What it adds is a way to name the program without a driver, with the numbers and the misses written down.

## 2026-12-22: how to find the program without a driver

Three ways were tried on this PC, each with a program rewriting files as fast as it could:

| Way | Result |
|---|---|
| Ask "who has this file open?" after each change | 0 of 200 files. The program has always closed it already |
| Look again and again at the files each busy program has open | 0 or 1 of 200 for 4 KB files, 15 to 28 of 200 for 1 MB files |
| Hold the file with an oplock and see who is stuck | 60 of 60 |

So: doors. Two other ways were not tested. Event tracing (ETW) needs admin rights. The Cloud Files API reports the program, but only for files turned into cloud placeholders, which changes the user's files.

## 2026-12-22: mistakes that changed the design

- **The wrong program got the evidence.** An unrelated program that happened to be opening files was seen at the doors. Now a visitor must stand still for as long as the door is shut.
- **Innocent `gzip` and `git` were accused** during a test with a busy PC. Nothing was paused, because tests may only pause their own programs. The rule about being at most doors and the "wrote enough" rule came from this.
- **A check that sounded right was wrong.** "The real visitor moves the moment the door opens" failed on a busy PC and struck out the real one. It was removed.
- **Some attacks got through.** First 1 of 30, later 5 of 24 on a very busy PC. Only the last visitor of a file got the evidence, and the antivirus or a bystander often came last. Two small repairs hid the problem in 120 calm runs without solving it. Now every recent visitor is a candidate and the rules choose between them.
- **Then an innocent program was paused.** It was one of the test's own helpers. With few sightings, chance is enough. So more sightings are needed as soon as anyone else is around, and the accused must be clearly ahead of every rival.
- **Then a zip tool hid the attacker** in 3 of 5 runs, because both looked equally guilty. The order of the visits separates them.
- **The door came back too early.** It was put back before the visitor had got through, so on a busy PC one visitor could meet the same door up to 63 times. HALT also took that for "was already standing somewhere else" and threw the evidence away. Pauses then took 1 to 12 seconds. It showed up while moving to .NET 10, but the .NET 9 version had the same fault, so its good numbers were partly luck. Slowest pause on a busy PC: 12.3 s in 91 runs before the repair, 0.73 s in 176 after it.
- **The first explanation was wrong.** The thread pool looked guilty. Measuring showed it was never more than 77 ms late.
- **Lesson:** test on a busy PC and repeat every case. `halt-bench stress` and `halt-bench zip` stay in the project for that.

## 2026-12-22: smaller choices

- **C# and .NET 10.** It started on .NET 9, because that SDK was already installed, and moved the same day, because Microsoft's support for .NET 9 ended in November 2026.
- **The practice list is written before the files.** Before that, a start that was cut off left a folder the locker did not recognise as its own.
- **Tell only by default.** Pausing the wrong program can lose work, so the user has to ask for it.
- **Changed files are restored, and the changed version is kept.** Both mistakes stay repairable.
- **The page replays a recording.** The real event is over in less than a tenth of a second.
- **The practice locker takes no folder.** A limit that does not exist as an option cannot be switched off.
- **Name:** HALT, Halts A Locking Threat. The first two commits use an earlier working name.
