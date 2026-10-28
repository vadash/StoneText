---
status: accepted
date: 2026-10-28
---

# A provider's native format is provider data, not conversion configuration

Each `ITtsProvider` declares the one native format it writes — container, sample rate, channel count, and the shape that container carries (a target bitrate for a framed container such as MP3, a sample width for a PCM one such as WAV) — and every consumer reads it from there: the snapshot's per-provider synthesis section, the work tree's file extension, the measurer the committed file is validated against, the recovery record, and the file name of a preview. Nothing in the conversion names a container of its own, and no per-container constant sits beside the provider's declaration.

The rejected alternative is the one that reads as simpler: keep `mp3` where the conversion already assumed it and branch to `wav` when the chunk's provider is Phonon. It fails in the way that matters. A second, authoritative-looking statement of the same fact drifts — the first patch that changes Edge's rate or bitrate updates the provider and leaves the conversion writing `.mp3` files the measurer rejects as a format mismatch, and the failure surfaces as corrupt audio rather than as a wrong constant. One source means the measurer, the extension, and the frozen record cannot disagree.

The cost is that the format must survive a trip through the speech contract, so `TtsProviderDescription` and `TtsSynthesisResult` carry a `TtsAudioFormat` instead of loose scalars, and the measurer takes the declared format rather than a hardcoded profile. The measurer is deliberately strict in that direction: a WAV whose header names another rate, a WAV that carries trailing bytes, and a declared format that names a target bitrate for a PCM container are all rejections, not coercions. Commit then measures the file against the frozen section and fails visibly when the two disagree, so audio that the checkpoint does not describe is never committed and never reused on resume.

Two consequences are load-bearing. The synthetic identity is a list of sections, one per provider that synthesizes the book, so a provider held by the registry but assigned no voice neither gets a section nor blocks a resume; comparing only participating sections is what keeps an MP3-only book resuming exactly as before. And the chunk limit used to plan the stream is the narrowest of the participating providers, taken before chunking, because the stream is planned once for all of them and a chunk is the unit of retry, not the unit an engine can take.
