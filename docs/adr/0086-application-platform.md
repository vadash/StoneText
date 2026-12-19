# Application platform: WPF host with isolated Python workers

StoneText uses C# WPF on .NET 10 LTS for its Windows desktop, with separate pinned CPython processes for BookNLP, Edge, OmniVoice, and STT. The split keeps the user's desktop stack while isolating ML dependencies from the UI; the portable bundle ships the runtimes, models, and FFmpeg, so a user needs no Python install and nothing is extracted into system temp.

A Python GUI was rejected: PySide6 or Tkinter adds a second GUI-grade runtime, the standard library has no MP3 playback, and a frozen interpreter is a poor host for the WPF shell. The analysis, speech, and transcription workers remain ordinary child processes behind their seams, so a worker failure is a named child failure, not a UI crash.
