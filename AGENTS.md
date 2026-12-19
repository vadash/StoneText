# StoneText

StoneText turns one book at a time into an audiobook on Windows. The four numbered screens - Book, Review, Casting, Conversion - import a book, analyze its chapters for characters and dialogue (offline BookNLP or online LLM), review and merge the cast, assign voices from Edge, Phonon, or OmniVoice, and export chapter audio (Ogg Opus parts or a single M4B audiobook); an optional Carry-over brings a finished book's character voices into the next book by name. The app is C# WPF on .NET 10. Analysis and synthesis run in pinned CPython workers and native provider binaries, and the portable bundle ships its runtimes, models, and FFmpeg, so the machine needs no Python install.

## Docs map

Read the doc that owns the task before starting. Do not copy a rule into this file; edit the owner and link it here.

| Task | Owner |
| --- | --- |
| Agent working rules: containment, deadlines, focus, probes, resolved failures | [working-rules](docs/agents/working-rules.md) |
| Build, cache, bundle, publish | [build](docs/agents/build.md) |
| Tests | [tests](docs/agents/tests.md) |
| Smoke and UI proof | [smoke](docs/agents/smoke.md) |
| Glossary, ADRs, domain language | [domain](docs/agents/domain.md) |
| Issues | [issue-tracker](docs/agents/issue-tracker.md) |
| Triage labels | [triage-labels](docs/agents/triage-labels.md) |
| C# style and dependency injection | [code-style](docs/code-style.md) |
| UI and XAML | [DESIGN](DESIGN.md) |
| Voice helper | [voice-helper](docs/agents/voice-helper.md) |
