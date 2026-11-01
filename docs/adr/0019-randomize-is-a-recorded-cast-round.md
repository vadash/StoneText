---
status: superseded by ADR-0021
date: 2026-11-01
---

# Randomize is a recorded cast round

Automatic casting must stay deterministic (identical inputs give identical output, and a resumed
conversion never recasts), yet the user expects a second press of a randomize action to produce a
different cast. The shipped pair of buttons could not do both: Recast seeded the plan with the
previous choices, so repeating it returned the identical cast. The decision: the cast state holds a
round number, `Randomize` opens a new round, the plan takes the round as one of its inputs, and the
conversion snapshot records it. The same round over the same book, catalog, filter, and manual
choices reproduces the same cast; a new round is a real recast. One pass covers every role without
a manual choice, the narrator, the unknown speaker, and the two fallback rows included, and never
moves a manual choice.

## Considered options

- Unrecorded randomness: a resumed conversion could not reproduce the cast it froze.
- One idempotent button: a press that visibly changes nothing is the complaint that started this.
