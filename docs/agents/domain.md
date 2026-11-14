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

The glossary and decisions sit at the repo root: `GLOSSARY.md` is the glossary and `docs/adr/` the
decision records. Read the ones relevant to the area before exploring; proceed silently when they do
not exist and never propose creating them upfront. `/domain-modeling`, reached through
`/grill-with-docs` and `/improve-codebase-architecture`, creates them as terms or decisions resolve.

Use glossary terms in issue titles, proposals, hypotheses, and test names; a needed concept that is missing is a term to reconsider or a gap to note for `/domain-modeling`.

Surface a conflict with an existing ADR by naming the ADR and why its decision should be reopened. Offer an ADR only for a real trade-off that is hard to reverse and surprising without context; code moves alone belong in the commit message.

An ADR is a title that states the decision plus one to three sentences, with no frontmatter and no section headings; record an alternative only when a future reader would plausibly propose it. Accepted is the default and git history is the date. A superseded record is its title plus one line after it naming its successor `ADR-NNNN` and what changed; once the successor restates the decision, delete the record and move its number and title under Retired in `docs/adr/README.md`. Retired numbers are never reused, and the next number is one past the highest in use.
