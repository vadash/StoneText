# Preview: FFmpeg decode, wave device, and a scoped cache

**FFmpeg decode to winmm.** The preview player decodes any provider container to mono 24 kHz 16-bit PCM through the bundled FFmpeg runner and plays it on a winmm wave device. `MediaPlayer` was rejected for unstated Windows codec coverage and `ffplay.exe` for ~100 MB bundle bloat. `Close` cancels decode, waits for FFmpeg to exit, and closes the device before any caller deletes the file.

**Derived preview cache.** Preview audio caches under `<data>/previews/<provider>/`, keyed by provider, voice id, catalog and worker revisions, device mode, sentence, and active pronunciation lexicon hash. The cache is derived data that survives cleanup, discard, and upgrades; deleting it costs one warm-up.

**Group-scoped warm-up.** Background warm-up follows conversion synthesis groups (one provider per group, releasing workers at batch boundaries, pausing during conversion), covering accent-selected voices plus every voice held by a cast role. A single voice failure stays marked failed while the batch continues.
