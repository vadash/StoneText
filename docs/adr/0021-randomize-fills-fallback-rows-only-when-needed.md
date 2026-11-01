---
status: accepted
date: 2026-11-01
---

# Randomize is a recorded cast round that fills fallback rows only when needed

Automatic casting must stay deterministic (identical inputs give identical output, and a resumed
conversion never recasts), yet the user expects a second press of a randomize action to produce a
different cast. The shipped pair of buttons could not do both: Recast seeded the plan with the
previous choices, so repeating it returned the identical cast. The decision: the cast state holds a
round number, `Randomize` opens a new round, the plan takes the round as one of its inputs, and the
conversion snapshot records it. The same round over the same book, catalog, filter, and manual
choices reproduces the same cast; a new round is a real recast. One pass covers every role without
a manual choice — the characters, the narrator, and the unknown speaker — and never moves a manual
choice.

A fallback row is part of that pass only when readiness needs one: a participating provider can
declare that a cast using it requires fallback voices, and only then does a pass fill that row. An
unneeded fallback row stays empty and reserves nothing, so the voices it would have held remain
available to roles. A manual fallback choice always stays, whether or not readiness needs it. A
later manual voice can bring in a provider that requires fallback: `Start` then names the rows still
to fill and the next `Randomize` fills them. A pass that would change nothing is disabled and opens
no round, so the round number never advances for a no-op.

## Considered options

- Fill both fallback rows on every pass, the previous decision: it reserves voices for a cast that
  cannot use them, shrinking the pool every pass draws from.
- Never fill a fallback row: a cast using Edge could never be randomized into readiness, because
  the row that makes it convertible would stay empty.

## Consequences

- Readiness decides whether a row is filled, not the button; the user still cannot be surprised by
  a full cast that `Start` refuses.
- A successful analysis clears every automatic assignment and returns the round to 0 with no
  automatic provenance, so a re-analysis never inherits an old round's fallback fill.
