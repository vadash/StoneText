---
status: accepted
date: 2026-11-01
---

# Only he/him/his and she/her count as casting evidence

The evidence suggestion was meant to prefill a character's casting preference from BookNLP's
referential pronoun counts, but the shipped rule treated any surface outside he/him/his and she/her
as a veto. BookNLP attributes `you`, `I`, `me`, and reflexives to nearly every speaking character,
so almost every row landed unrestricted and nothing prefilled. The decision: only the two families
count, every other surface is ignored and never a veto, and a tie or no counting surface stays
unrestricted. Counts still decide presence, never confidence.

## Considered options

- Keep the strict rule: honest, and useless, because the signal that was present in real output
  was thrown away.
- Count `they`/`them` as a tie: uninformative about the two voice families, and it would veto a
  character the narrator ever refers to in the plural.

## Consequences

- The preference shows its source (from pronouns, or yours), so an evidence value is never
  mistaken for a user choice.
- Merged characters keep the existing rule: disagreeing suggestions conflict to unrestricted.
