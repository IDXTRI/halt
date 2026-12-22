# Progress

## 2026-12-22: first version

Works:
- Notices locking in place, by copy, and with the start and end left alone
- Finds, pauses and ends the program; restores the files
- 0 false alarms in 18 runs of ordinary work
- 39 tests pass
- Paused the right program in 103 of 103 attacks on a busy PC and in 20 of 20 with a zip tool on the same files
- Renamed to HALT
- Demo page in English and Arabic

Not done or not tested:
- Programs running as administrator
- 32-bit programs
- `watch --pause` on programs that the tests did not start
- Real ransomware (and it never will be)
- Large folders. The tests use 160 files, about 12 MB. The limit is 4,000 files or 2 GB
- How much battery and processor time a long watch uses

Next, in this order:
1. Move to .NET 10
2. Remember locked files across alarms, so slow locking is paused too
3. Decoy files, for Zip and Office files locked only in the middle
4. Decide sooner when a zip tool reads the same files
5. Keep more than one safe copy of each file
