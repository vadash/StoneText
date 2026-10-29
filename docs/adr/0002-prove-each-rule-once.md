---
status: accepted
date: 2026-10-26
---

# Prove each rule once, in the layer that can see it

StoneText proves a rule in exactly one of three layers: a seam test, which owns logic, state transitions, and invariants over real files; a smoke scenario, which owns only what a seam cannot see, meaning the real WPF surface, UIA reachability, the real process tree, and a real bundled binary; or a verdict, which is a pure function over recorded evidence and never restates a seam rule. Each rule is proven once, by the layer that can see it, so a second proof of the same rule gets deleted rather than trusted as extra safety.

## Consequences

- The contract budgets verification lines at or below the product's line count, and the deletion test is what holds that budget. The ratio is reported on every `-Mode Verify` run by `build/checks/LineCount.ps1` against `build/line-count-baseline.json` — four layer counts, the ratio, and the baseline it replaced — and never gated, because a gate on a ratio buys tests written to pass a gate ([#54](https://github.com/vadash/StoneText/issues/54)).
- Delete a proof when you cannot name a plausible consumer-visible bug it alone catches.
- A rule belongs in the glossary or the acceptance table, a measurement in the evidence file, and the story in the commit.
- Proof of byte identity lives at the finalization seam, where both metadata copies are written and compared.
- The smoke stops restating seam rules; a smoke criterion that repeats a seam assertion is a defect in the smoke.
