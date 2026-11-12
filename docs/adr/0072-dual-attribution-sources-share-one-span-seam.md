# Dual attribution sources share one span-keyed seam

BookNLP-fed LLM correction gave bad probe results while the edgetts extract-merge-assign run looked clean and offline BookNLP must stay the default, so both BookNLP and the LLM extract-auto-merge-assign module emit the same characters-with-spans shape and Review and every later stage take either source unchanged; the sentence-code map stays inside the LLM module and no BookNLP-fed correction path continues.

## Considered Options

- Keep BookNLP-fed correction as primary: rejected, probe results were bad and tuning it further spends the control chapters on a hybrid neither pipeline uses.
- Sentence codes downstream: rejected, synthesis planning needs exact SourceSpan offsets and sentence granularity would re-chunk paragraphs and invalidate checkpoint resume identity.

## Consequences

- Review merge, DialoguePassages, the synthesis planner, the snapshot, and provenance reuse unchanged across sources.
- The LLM adapter owns span mapping internally; downstream never sees per-sentence codes.
