# Voice reference transcripts come from faster-whisper in an isolated worker

OmniVoice clones best with exact `ref_text` per reference clip, and nothing in the pinned closure transcribes. Of the shortlist, only faster-whisper meets offline portable, Windows x64 wheels, native word timestamps with punctuation, ~1 GB CTranslate2 pin, and CPU-side execution while the CUDA-only OmniVoice worker (~3.25 GB resident, no CPU fallback) holds the GPU. Generative alternatives (Canary Qwen 2.5B, Granite Speech 8B, Voxtral) give no word timestamps and cost 5–16 GB VRAM; Parakeet TDT emits unpunctuated lowercase and needs a second model; hosted STT is not offline and the Phonon name collides with the TTS provider id. A separate `workers/stt/` plus `runtime/stt/` costs one more interpreter tree but keeps failure domains and VRAM lifecycles apart; Moonshine ONNX on CPU stays the fallback.

## Considered Options

- Same-worker STT plus synthesis: rejected, it merges failure domains and co-residents two models on one CUDA context.
- Isolated STT worker with faster-whisper plus distil-large-v3 (int8): picked, it runs CPU-side or sequential and never contends with synthesis.
