---
status: accepted
date: 2026-10-26
---

# Prove each rule once, in the layer that can see it

StoneText proves a rule in exactly one of three layers: a seam test, which owns logic, state transitions, and invariants over real files; a smoke scenario, which owns only what a seam cannot see, meaning the real WPF surface, UIA reachability, the real process tree, and a real bundled binary; or a verdict, which is a pure function over recorded evidence and never restates a seam rule. Each rule is proven once, by the layer that can see it, so a second proof of the same rule gets deleted rather than trusted as extra safety.

## Consequences

- Verification lines stay at or below product lines. Every `-Mode Verify` run prints the ratio and no run gates on it, because a gate on a ratio buys tests written to pass a gate.
- Delete a proof when you cannot name a plausible consumer-visible bug it alone catches.
- A rule belongs in the glossary or the acceptance table, a measurement in the evidence file, and the story in the commit.
- Proof of byte identity lives at the finalization seam, where both metadata copies are written and compared.
- The smoke stops restating seam rules; a smoke criterion that repeats a seam assertion is a defect in the smoke.
