# Domain Docs

## Layout: single-context

- Root `CONTEXT.md`: domain glossary and context.
- Root `docs/adr/`: architecture decision records.

## Before exploring

Read `CONTEXT.md` and ADRs relevant to the area being explored.

If these files do not exist, proceed silently. Do not propose creating
them upfront. `/domain-modeling`, reached through `/grill-with-docs`
and `/improve-codebase-architecture`, creates them when terms or decisions
are resolved.

## Vocabulary

Use the glossary's terms in issue titles, proposals, hypotheses, and
test names. If a needed concept is missing, reconsider the term or note
the gap for `/domain-modeling`.

## ADR conflicts

Surface any conflict with an existing ADR. Name the ADR and explain
why the decision should be reopened.

## Writing ADRs

Offer an ADR only for a real trade-off that is hard to reverse and
surprising without context. Code moves alone belong in the commit message.

Use a title and one to three sentences. Add Decision, Considered Options,
or Consequences sections only when they add information. Include only
alternatives a future reader would plausibly propose.

For retained superseded ADRs, use
`status: superseded by ADR-NNNN` frontmatter.
If the successor fully restates the decision, retire the old file and
record its number and title in the retired table in `docs/adr/README.md`.
Retired numbers are never reused. The next number is one past the highest
number used in a file or the retired table.

See the domain-modeling skill's `ADR-FORMAT.md` for the full format and
retirement rules.
