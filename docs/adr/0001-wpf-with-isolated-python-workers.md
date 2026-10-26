---
status: accepted
---

# WPF with isolated Python workers

StoneText uses C# WPF on .NET 10 LTS for its Windows desktop, with separate pinned CPython processes for BookNLP and Edge. This accepts a second language to keep the user's chosen desktop stack without coupling ML dependencies to the UI or reimplementing Edge TTS; the self-contained folder ships runtimes, models, and FFmpeg rather than requiring machine setup or extracting executables into system temp.

A Python/PySide6 or Tkinter GUI was considered and rejected: a second GUI-grade runtime, no built-in MP3 playback in the standard library, and frozen-interpreter limits that do not apply to a .NET host.

Detail and verification requirements live in [issue #11](https://github.com/vadash/StoneText/issues/11). [Windows runtime research](../research/windows-runtime.md) records the primary-source evidence; [spec/evidence.md](../spec/evidence.md) records what has been measured.
