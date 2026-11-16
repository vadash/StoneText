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

The portable bundle keeps the app's run data beside the exe: `data/logs/stonetext-YYYYMMDD.log` and `data/work/<conversion-id>/` (`snapshot.json`, `recovery.json`, `native/`, `analysis/`). Query a generated JSON artifact instead of dumping it: `read <file>?q=.failure`.
Live LLM probes run sequential, one in-flight request per entry, ~2s spacing; fan-out drops connections. Vendor reasoning switches live in `docs/research/llm-payload.md` (Nemotron `chat_template_kwargs`, OpenAI-shape `temperature`).

## Glossary and decisions

The glossary and decisions sit at the repo root: `GLOSSARY.md` is the product glossary and `docs/adr/` the active decision set. Read the glossary before exploring; read the active ADR set when the task touches architecture. The active set is the only decision surface; old numbers in code comments are mapped by `docs/adr/README.md`. Proceed silently when they do not exist and never propose creating them upfront. `/domain-modeling`, reached through `/grill-with-docs` and `/improve-codebase-architecture`, creates them as terms or decisions resolve.

Build vocabulary lives in `docs/agents/build.md`, not the glossary.

Use glossary terms in issue titles, proposals, hypotheses, and test names; a needed concept that is missing is a term to reconsider or a gap to note for `/domain-modeling`.

Surface a conflict with an existing ADR by naming the ADR and why its decision should be reopened. Offer an ADR only for a real trade-off that is hard to reverse and surprising without context; code moves alone belong in the commit message.

An ADR is one file per decision family, not per decision. The title states the family; the body is a short intro plus bold lead-ins, with no `##` headings by default. Record an alternative only when a future reader would plausibly re-propose it, and a consequence only when the body does not already state it. Layout, sizes, steps, fields, enums, and test procedures are spec, not ADR content; they live in `DESIGN.md`, the issue or spec, code, or the lane doc. The active set is capped at 6–9k tokens (about 36k characters); combine or retire before adding past the cap. `docs/adr/README.md` owns the full format, map, and budget.

A minor change edits the family record in place; git history is the old state. A major change, or a change to half the family, writes a new family record that restates the current family, deletes the old file, and updates the map. Split a family that is too broad; merge two that are one decision. Never keep a one-line stub in the active folder. Retired numbers are never reused; the next number is one past the highest in use.
