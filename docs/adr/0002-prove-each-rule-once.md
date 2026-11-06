# Prove each rule once, in the layer that can see it

StoneText proves a rule in exactly one of three layers: a seam test, which owns logic, state transitions, and invariants over real files; a smoke scenario, which owns only what a seam cannot see — the real WPF surface, UIA reachability, the real process tree, and a real bundled binary; or a verdict, a pure function over recorded evidence that never restates a seam rule. A second proof of the same rule is deleted rather than trusted as extra safety, and so is a proof you cannot tie to a plausible consumer-visible bug it alone catches; a smoke criterion that repeats a seam assertion is a defect in the smoke.

Proof of byte identity lives at the finalization seam, where both metadata copies are written and compared.
