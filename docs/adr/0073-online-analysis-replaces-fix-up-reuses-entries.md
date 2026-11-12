# Online analysis replaces the fix-up pass and reuses LLM entries

The BookNLP-fed correction probe gave bad results while the extract-auto-merge-assign shape looked clean, so the VoiceFix pass, its FixUp rail stop, the snapshot voice_fix record, and the provenance rewrite are deleted and analysis offers offline BookNLP or online analysis instead; both paths call through the same hand-edited .env JSONL entries in line order with no second credential shape.

## Considered Options

- Keep the fix-up as a third path beside the two sources: rejected, a failed-metric pass invites re-tuning and keeps a rail stop, snapshot field, and rewrite with no reader.
- Per-stage credential triples for online analysis: rejected, two credential systems for one env file is pure confusion.

## Consequences

- BookNLP ships as-is, online analysis self-attributes from raw chapter text, and Review and every later stage take either source unchanged.
- Retiring the fix-up also retires its rail stop, its switch commands, and its over-merge guardrails; a future correction idea starts as a new proposal, not a revival.
