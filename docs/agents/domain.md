# Domain Docs

Single context, both at the repo root: `CONTEXT.md` is the glossary and `docs/adr/` the decision records. Read the ones relevant to the area before exploring; proceed silently when they do not exist and never propose creating them upfront. `/domain-modeling`, reached through `/grill-with-docs` and `/improve-codebase-architecture`, creates them as terms or decisions resolve.

Use glossary terms in issue titles, proposals, hypotheses, and test names; a needed concept that is missing is a term to reconsider or a gap to note for `/domain-modeling`.

Surface a conflict with an existing ADR by naming the ADR and why its decision should be reopened. Offer an ADR only for a real trade-off that is hard to reverse and surprising without context; code moves alone belong in the commit message.

An ADR is a title that states the decision plus one to three sentences, with no frontmatter and no section headings; record an alternative only when a future reader would plausibly propose it. Accepted is the default and git history is the date. A superseded record is its title plus one line after it naming its successor `ADR-NNNN` and what changed; once the successor restates the decision, delete the record and move its number and title under Retired in `docs/adr/README.md`. Retired numbers are never reused, and the next number is one past the highest in use.
