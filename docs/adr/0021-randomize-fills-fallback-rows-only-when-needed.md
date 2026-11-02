# Randomize is a recorded cast round that fills fallback rows only when needed

Automatic casting must stay deterministic (a resumed conversion never recasts), yet a second
randomize press must produce a different cast. The cast state holds a round number: `Randomize`
opens a new round, the plan takes it as an input, and the conversion snapshot records it. The same
round over the same book, catalog, filter, and manual choices reproduces the cast. One pass covers
every role without a manual choice — characters, narrator, unknown speaker — and never moves a
manual choice; a pass that would change nothing is disabled and opens no round.

A fallback row is part of that pass only when readiness needs one: a provider can declare that a
cast using it requires fallback voices, and only then does a pass fill that row. An unneeded row
stays empty and reserves nothing, so the voices remain available to roles; a manual fallback choice
always stays. A later manual voice can bring in a provider that requires fallback: `Start` names the
rows still to fill and the next `Randomize` fills them.

Filling both rows every pass reserved voices for a cast that could not use them and shrank the pool
every pass draws from; never filling a row left an Edge cast unable to reach readiness. Readiness, not
the button, decides, so `Start` never refuses a full cast. A successful analysis clears every
automatic assignment and returns the round to 0, so a re-analysis never inherits an old round's fill.
