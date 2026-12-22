I built a brake for ransomware. It is called HALT: Halts A Locking Threat.

Ransomware locks your files one by one. HALT watches a folder on Windows, finds the program that is doing it, pauses it, and puts the files back.

In my test, a harmless practice program locks 160 files in 146 ms. With HALT it is usually paused after 50 to 110 ms, with 11 to 16 files locked, and all 160 come back.

The hard part was a simple question: who changed this file? Windows does not tell you. Commercial tools use a driver to find out. I wanted to do it with a normal program.

My first two ideas failed. The third one worked: hold the next file shut for a moment, and see which program is stuck waiting for it.

What I learned: test on a busy PC. On a quiet one, 120 attacks in a row were stopped. Then I ran git, zip and a build beside it, and some attacks got through. One fix even made it pause an innocent program from my own test. After the real fix it stopped 103 of 103, and accused nobody else.

It does not catch everything. Very slow locking and programs running as administrator get past it, and the README lists the rest.
