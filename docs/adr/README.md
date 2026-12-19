# Architecture decisions

The active set is a current-state reading surface, not a history. One file per decision family; old per-decision records are removed, and git history holds them.

## Rules

- **Default is zero edits.** Every new family and every new paragraph inside an existing family must clear three proofs (hard to reverse, surprising without context, real trade-off). A plan saying "update ADR X" checks this gate; leave the ADR untouched if nothing clears it.
- **Rot test & 30-second lookup test.** Record only decisions, rejected alternatives, and invisible invariants — omit parameters, thresholds, defaults, CLI flags, filter strings, migration footnotes, and walkthroughs recoverable from code in 30 seconds.
- **Hard caps & cross-family check.** ≤ 3,000 chars per family, ≤ 600 chars (≤ 3 sentences) per paragraph, ≤ 36,000 chars across `docs/adr/[0-9]*.md` (enforced by git hooks). Always `grep` sibling ADRs when changing a decision. Full format: `skill://domain-modeling/ADR-FORMAT.md`.

| Record | Scope | Supersedes |
| --- | --- | --- |
| [0086](0086-application-platform.md) | WPF host with isolated Python workers | 0001 |
| [0088](0088-build-and-release.md) | Three scripts that trust the cache; hard links; build tooling | 0003–0005, 0009–0010, 0012, 0055, 0060, 0062–0063 |
| [0089](0089-provider-runtime.md) | Pinned children, declared formats, CUDA-only GPU | 0006–0007, 0011, 0013–0014, 0028 |
| [0090](0090-data-and-configuration.md) | User data under the data root; strict schema; settings writes | 0016, 0029, 0037, 0041 |
| [0091](0091-logging-and-activity.md) | Log is forensic; Activity is the user-facing stream | 0030–0032, 0076–0077 |
| [0092](0092-analysis.md) | Direct EPUB extraction; two attribution sources behind one span seam | 0072–0075; stale 0070–0071 |
| [0093](0093-casting.md) | Manual static roles, co-occurrence/age-aware Randomize, bans narrow | 0018, 0038–0040, 0042–0043, 0085 |
| [0095](0095-conversion.md) | Three synthesis groups, resilient fallback, optional Whisper audit | 0025–0026 |
| [0096](0096-audio-export.md) | Single-pass mastering, commit quality gates, tags, and optional M4B | 0061, 0064–0067 |
| [0097](0097-voice-helper.md) | In-app screen for creation and saved-voice editing | 0047–0052 |
| [0099](0099-preview.md) | FFmpeg decode, wave device, and a scoped cache | 0008, 0020, 0027 |
| [0100](0100-ui-and-interaction.md) | In-window failures and dark default | 0022–0023, 0033–0034, 0036, 0044, 0079 |
| [0101](0101-custom-voice-folders.md) | Custom-voice folders as storage, identity, and transfer | 0098 |
| [0102](0102-carry-over-review.md) | Pending one-to-one carry-over review with explicit application | 0094, 0045–0046, 0078 |

## Retired

Old per-decision records are removed; git history holds them. Code comments may cite an old number; the Supersedes column above maps it to the active family.

- **0087** (verification and smoke): retired; those rules live in [docs/agents/tests.md](../agents/tests.md) and [docs/agents/smoke.md](../agents/smoke.md).
- **0094** (automatic carry-over): superseded by 0102.
- **0098** (custom-voice package): superseded by 0101.
