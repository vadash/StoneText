# Agent working rules

Cross-cutting rules for every agent. Build mechanics live in [build](build.md); smoke isolation lives in [smoke](smoke.md).

## Containment

Every agent-created build, test, research, and prototype artifact goes under `.work/`. Ad-hoc scripts, dumps, extracts, and probes go under `.work/scratch/<topic>/`, never `/tmp`, `$TEMP`, or `$HOME`. Run entry points through `build/BuildKit.ps1`; do not set cache or temp paths by hand, install a global tool, change a global toolchain default, or build outside the repository. A tool that cannot stay contained is a prerequisite to report, not an exception to make.

## Deadlines

Every child a build script starts goes through `build/core/ProcessRunner.ps1` with a finite wall-clock deadline, kill-on-close job ownership, and whole-tree terminate and reap on expiry. Never launch an unbounded wait. If enforcement is impossible, stop before launch and report the prerequisite. Budgets live in [build](build.md).

## Focus

Start every test, build, and smoke run from a background or hidden console. UI work runs on a separate Windows desktop or as a never-activating background process; only a step that needs the interactive render pipeline or OS file picker may show a window there, launched background and never activated. A smoke process that owns the user's foreground window fails the run. Details: [smoke](smoke.md).

## Probes and proofs

Write experiment programs with the file tool and run them by path; cap inline `python -`/`powershell -c` at about 10 lines. Persist shared probe fixtures under `.work/scratch/<topic>/` across waves; clean only true disposables. Keep only the most important end-to-end proofs in routine loops. A live-service scenario (Edge catalog, Edge synthesis, BookNLP big-model analysis) is once-and-done: rerun it only when the code it exercises changed.

## Resolved failures

Each failure lives where its guard lives: the module comment states the constraint, the test pins the regression, the ADR records the trade-off a future reader would re-litigate, and the agent doc owns the lane's durable rules. Read the guard you are about to touch; do not re-debug it.
