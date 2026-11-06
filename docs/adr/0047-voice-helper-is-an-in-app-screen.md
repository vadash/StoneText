# Voice helper is an in-app screen, not a second executable

A lightly-tested OmniVoice custom-voice helper was proposed as a tab or a second exe. A second exe cannot share the DATA root with the running app (login-session `SessionMutex`, exclusive `DataRootLock`), needs its own config filename (`ConfigStore` hardcodes `config.json`), a second publish plus manifest/layout edits (the release assumes exactly one `StoneText.exe` set), so we ship it as an unnumbered Voice screen beside Settings, outside the five-step lock; it reuses `ApplicationFolder`, the bundled FFmpeg pair, and the picker patterns with zero publish, mutex, lock, or config changes.

## Considered Options

- Second exe beside the portable bundle: rejected, it duplicates mutex, lock, config, publish, and manifest surface for a helper.
- Unnumbered Voice screen: picked, it reuses the shell, DATA root, workers, and refusal-line habits.

## Consequences

- The helper writes voice packages under `<data>/voices/omnivoice/`; cleanup and discard never touch that area (ADR-0016).
- Helper verification stays light on purpose: no UI-simulation or full end-to-end proofs (AGENTS.md).
