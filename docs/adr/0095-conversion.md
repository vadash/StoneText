# Conversion: three synthesis groups, resilient fallback, optional Whisper audit

**Three resource groups.** Simultaneous synthesis is bounded by online, CPU, and GPU groups derived from each provider's declared requirements and device mode. Groups run concurrently, while inside a group only one provider synthesizes at a time and stops outgoing resident workers at the boundary so two models never share a GPU. Width settings live per provider in `config.json` (leaving core zero free on CPU) and apply on restart.

**Bounded retry and non-permanent fallback.** Retryable online failures retry with bounded exponential backoff and deterministic jitter before switching the role to its reserved fallback voice; retryable local failures (including Phonon crashes) retry once without backoff and fail rather than falling back. Permanent refusals never retry or fall back.

**Cooldown recovery.** Fallback is not permanent for the book: after a cooldown window of time or fallback chunks, one serialized probe retries the assigned voice and restores it on success. Switches log at Warning and appear as Activity warnings; recoveries appear as Activity notes, and completion summarizes fallback counts.

**Optional Whisper synthesis audit.** Under `verify_synthesis` (`off`, `flagged` default, `local`), freshly committed chunks transcribe through the bundled `faster-whisper` worker (`transcribe_only`, no diarization) and compare against normalized expected speech text, forgiving minor proper-noun near-matches. `flagged` audits only rate-outlier or retried chunks (skipping Whisper launch when none qualify); `local` audits all non-online chunks.

**One-model GPU exclusion during audit.** TTS resident workers release before Whisper runs, and Whisper exits before failing chunks regenerate at advancing attempt indices (capped retries). Chunks wait for audit before chapter export; if all takes still fail, the lowest-WER take commits with a warning. A missing STT runtime leaves verification unbound with a warning rather than blocking conversion.
