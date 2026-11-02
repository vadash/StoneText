# Only he/him/his and she/her count as casting evidence

The evidence suggestion prefills a character's casting preference from BookNLP's referential pronoun
counts. The shipped rule treated any surface outside he/him/his and she/her as a veto, but BookNLP
attributes `you`, `I`, `me`, and reflexives to nearly every speaking character, so almost every row
landed unrestricted and nothing prefilled. Only the two families count now: every other surface is
ignored and never a veto, a tie or no counting surface stays unrestricted, and counts still decide
presence, never confidence.

`they`/`them` stays out because it is uninformative about the two voice families and would veto a
character the narrator ever refers to in the plural.

The preference shows its source (from pronouns, or yours), so an evidence value is never mistaken for
a user choice. Merged characters keep the existing rule: disagreeing suggestions conflict to
unrestricted.
