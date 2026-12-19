# Domain Docs

## Module map

Start here when a failure names a provider or a stage: each row is its source folder and the bundle runtime it drives.

| Module | Source | Bundle runtime |
| --- | --- | --- |
| Phonon (`ptts.exe`) | `src/StoneText.App/Phonon` | `runtime/phonon` (CPU), `runtime/phonon-cuda` |
| Edge | `src/StoneText.App/Edge` | `runtime/edge` |
| OmniVoice | `src/StoneText.App/OmniVoice` | `runtime/omnivoice` |
| STT | `src/StoneText.App/Stt` | `runtime/stt` |
| BookNLP | `src/StoneText.App/Analysis`, `workers/booknlp` | `runtime/booknlp` |
| Conversion | `src/StoneText.App/Conversion`, `src/StoneText.App/Workflow` | — |

A provider's wording can live in its vendored executable, not the repo: reproduce with `<bundle>/runtime/<provider>/<exe> --help`, and treat that help as the flag authority.

## Field data

The portable bundle keeps the app's run data beside the exe: `data/logs/stonetext-YYYYMMDD.log` and `data/work/<conversion-id>/` (`snapshot.json`, `recovery.json`, `native/`, `analysis/`, `anchors/`). Query a generated JSON artifact instead of dumping it: `read <file>?q=.failure`.
Live LLM probes run sequential, one in-flight request per entry, ~2s spacing; fan-out drops connections.

## Glossary and decisions

The glossary and decisions sit at the repo root: `GLOSSARY.md` is the product glossary and `docs/adr/` the active decision set. Read the glossary before exploring; read the active ADR set when the task touches architecture. The active set is the only decision surface; old numbers in code comments are mapped by `docs/adr/README.md`. Proceed silently when they do not exist and never propose creating them upfront. `/domain-modeling`, reached through `/grill-with-docs` and `/improve-codebase-architecture`, creates them as terms or decisions resolve.

Build vocabulary lives in `docs/agents/build.md`, not the glossary.

Use glossary terms in issue titles, proposals, hypotheses, and test names; a needed concept that is missing is a term to reconsider or a gap to note for `/domain-modeling`.

Surface a conflict with an existing ADR by naming it and why its decision should be reopened. ADR gating, hard caps, Rot test, and retirement rules live in [docs/adr/README.md](../adr/README.md) and `skill://domain-modeling/ADR-FORMAT.md` — do not restate them here.
