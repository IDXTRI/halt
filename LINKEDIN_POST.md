I built a brake for ransomware. It is called HALT: Halts A Locking Threat.

Ransomware locks your files one by one. HALT watches a folder on Windows, finds the program that is doing it, pauses it, and puts the files back.

In my test, a harmless practice program locks 160 files in 150 ms. With HALT it is paused after about 60 ms, with around 12 files locked, and all 160 come back.

The hard part was a simple question: who changed this file? Windows does not tell you. Commercial tools use a driver to find out. I wanted to do it with a normal program.

My first two ideas failed. The third one worked: hold the next file shut for a moment, and see which program is stuck waiting for it.

What I learned: an average hides the important run. Most attacks were stopped in 60 ms, but 1 in 30 was not stopped at all. The average looked great and the brake was still broken. After the fix, 120 attacks in a row were stopped.

It does not catch everything. Very slow locking and programs running as administrator get past it, and the README lists the rest.
