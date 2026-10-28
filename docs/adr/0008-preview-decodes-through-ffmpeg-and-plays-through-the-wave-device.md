---
status: accepted
date: 2026-10-28
---

# Preview decodes through the bundled FFmpeg and plays through the wave-output device

The preview player decodes the file its provider wrote to PCM mono 24 kHz 16-bit with the bundled FFmpeg, through the same tool runner every other FFmpeg child uses, and writes that buffer to one winmm wave-output device. The file's extension plays no part: FFmpeg reads the container, so MP3, WAV, and Ogg share one path. No media framework is involved and no player binary is staged: `ffplay.exe` sits in the pinned archive and stays there.

The rejected alternative is the one that shipped first and reads as simpler: hand the path to `System.Windows.Media.MediaPlayer` and let the machine decide. It fails where the preview is the only proof — WPF's codec coverage on a clean Windows 11 install is unstated in the API documentation and has never been tested here ([windows-runtime.md](../research/windows-runtime.md)), so a preview that works on this developer machine would be a bet on every user's machine, and the only visible result of losing that bet is silence with no reason attached.

The cost is one native call surface (`waveOutOpen`/`Write`/`Reset`/`UnprepareHeader`/`Close` over a pinned buffer) and a decode step before playback. The decode is cheap enough to be uninteresting: 65 ms for a 2.6 s sentence and 38 ms to the first samples of a 60 s file. Staging `ffplay.exe` instead would put 103 MB into the bundle to move one command-line call into another process, and it would still need the same PCM shape to report a playback failure as text.

Two consequences are load-bearing. The player owns a background task, not a file handle: `Close` cancels the decode, waits for the child to be gone, closes the device, and only then does the caller delete the file, which is what keeps the work tree's delete path from failing on a held handle. And the decode deliberately asks FFmpeg for the device's format rather than converting later, so the buffer the device receives is already the format it opened with, and no resampling sits between the provider's container and the speaker.
