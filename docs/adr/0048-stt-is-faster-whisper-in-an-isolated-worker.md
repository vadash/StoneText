# Voice reference transcripts come from faster-whisper in an isolated worker

OmniVoice clones best with exact `ref_text` per reference clip, and nothing in the pinned closure transcribes. Of the shortlist, only faster-whisper meets offline portable, Windows x64 wheels, native word timestamps with punctuation, and a ~1 GB CTranslate2 pin. Generative alternatives (Canary Qwen 2.5B, Granite Speech 8B, Voxtral) give no word timestamps and cost 5–16 GB VRAM; Parakeet TDT emits unpunctuated lowercase and needs a second model; hosted STT is not offline and the Phonon name collides with the TTS provider id. A separate `workers/stt/` plus `runtime/stt/` costs one more interpreter tree but keeps failure domains and model lifecycles apart from synthesis.

The engine runs CUDA first: `device=cuda` with `float16` on the first visible device. Transcribing a dropped chapter is the only work the Voice helper does, and it does not run against a synthesizing book, so the GPU is idle while it waits; a CPU pass over a 48-minute chapter costs tens of minutes of several cores for a result the GPU finishes several times faster. On a machine with no visible device, or when a CUDA build cannot load, the worker falls back to CPU `int8` and reports the device in its `done` event. A CUDA run that fails after the model loaded is retried once on CPU. CTranslate2 loads cuBLAS lazily, so the runtime stages `cublas64_12.dll`, `cublasLt64_12.dll`, and `cudart64_12.dll` hard-linked from the omnivoice runtime's pinned torch wheel: same bytes, no second download, and no version drift between the two CUDA consumers.

## Considered Options

- Same-worker STT plus synthesis: rejected, it merges failure domains and co-residents two models on one CUDA context.
- CPU-only STT while a synthesis worker holds the GPU: rejected. The helper does not run against a synthesizing book, and the CPU path is minutes of several cores for a result the GPU finishes several times faster.
- Isolated STT worker with faster-whisper plus distil-small.en on CUDA, CPU int8 fallback: picked.

## Consequences

- The CUDA path needs a working driver and the three toolkit DLLs staged beside CTranslate2. The worker self-check fails by name when a visible device exists but the CUDA engine cannot load, so a bundle that lost the links cannot ship.
- A machine without an NVIDIA device still transcribes; the `done` event reports `device: "cpu"`. The duration pre-check reads through `av.open`, the same decoder faster-whisper uses, so WAV, MP3, and M4A/AAC pass it; Python's `wave` module opens RIFF only.
- CTranslate2 has no Ampere floor here: the pinned runtime loads on Turing (7.5) and newer, unlike the Phonon runtime ([ADR-0011](0011-cuda-is-the-only-gpu-backend.md)).
