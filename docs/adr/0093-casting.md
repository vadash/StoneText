# Casting: manual static roles, co-occurrence/age-aware randomize, bans narrow

**Cast evidence prefills preference.** Offline BookNLP counts referential `he/him/his` and `she/her` pronouns only (ties stay unrestricted); online analysis supplies gender and coarse age tags. Preference tracks its source (pronouns, online tag, user), and disagreeing merged suggestions become unrestricted. `System` stays gender- and age-unknown, with an optional remembered `system` voice in `config.json`.

**Bans narrow automatic casting only.** Banned and multilingual voices stay visible and hand-assignable, and notes are display/filter text casting never reads. Bans, notes, and remembered voices live in `config.json`; per-provider exclusions live only in screen memory for the loaded book and reset on switch or restart.

**Randomize fills character roles only.** All four static roles (narrator, fallback female, fallback male, unknown speaker) are hand-assigned and required before Randomize or conversion. Allocation runs priority-ordered maximum bipartite matching by descending passage count; static-role voices are never reused automatically, fallback roles never auto-fill, and manual assignment is never gated by eligibility.

**Age and co-occurrence guards.** Child voices never enter non-child auto-cast pools, while child roles prefer child voices before gracefully widening. When distinct voices run out, reuse minimizes summed same-chapter dialogue co-occurrence weight against current holders before age tier and usage, keeping characters in the same scene on distinct voices deterministically per cast round.

**Per-role speed.** Optional per-role speed overrides freeze into the conversion snapshot and forward to providers declaring speed control (Edge, OmniVoice); providers without speed control (Phonon) reject non-default speeds visibly instead of silently ignoring them.
