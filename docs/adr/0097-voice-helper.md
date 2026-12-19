# Voice helper: an in-app screen for decoded audio and reference clips

**In-app screen, not a second executable.** A second exe cannot share the data root under the session mutex/lock and would fork config, publish layout, and inline refusal conventions. Creation stays OmniVoice-only under `<data>/voices/omnivoice/`; saved-voice browsing and editing cover both OmniVoice and Phonon folders. Verification stays unit-level and failures surface inline, never as dialogs.

**Decoded audio only.** Creation accepts decoded audio (MP3, WAV, M4A, OGG, FLAC) dropped in order into a temporary merged timeline that resets on new drop or exit. Encrypted formats (`.aax`) and video are refused inline: DRM removal is a legal boundary, not a codec gap.

**Isolated staged STT worker.** Reference transcripts and speaker turns come from an offline worker (`HF_HUB_OFFLINE=1`) that runs Whisper, unloads it, diarizes with pyannote on GPU, and merges on CPU so the two models never share VRAM (falling back to CPU without CUDA). Multi-speaker overlap spans and distant unassigned words are excluded so reference clips stay clean. WhisperX and NeMo were rejected to avoid a second pipeline and pin set.

**Piece packing and golden loudness matching.** Pieces cut per speaker on punctuation and pauses, dropping bare interjections and overlaps while preserving casing and punctuation for prosody cues, and rank normal-pace clips ahead of pace outliers for the default golden clip. Kept clips match the golden clip's loudness via bundled two-pass `loudnorm` (no EQ/denoise/de-reverb); unmeasured loudness warns inline and saves without `loudnorm` rather than failing silently.

**Unified creation and saved-voice editor.** Creation owns speaker review, Keep/Golden selection, verbatim transcript edits, and per-speaker save (persisting `golden_clip` per [ADR 0101](0101-custom-voice-folders.md)). Saved-voice detail edits metadata, transcripts, and clip retention atomically without rewriting WAV audio, plays OmniVoice clips directly (and Phonon via shared audition), and stages unsaved or external-conflict choices inline.
