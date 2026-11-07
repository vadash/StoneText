# Every .work location has a named writer and cleaner

`scratch/test-run` reached 655k entries with no deleter while `portable` stayed small through hardlinks. Every `.work` directory root now records one named writer and one named cleaner in `docs/agents/build.md`, with an explicit `none` plus its reason counting as named, so growth always has an owner.

## Consequences

One row per directory root; the five zero-hit legacy paths list once as retired. `docs/agents/build.md` owns the table; code comments and the glossary point at it and carry no second copy.
