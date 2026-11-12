# Online analysis is a source choice on the Book screen

The analysis stage offers offline BookNLP or online LLM analysis beside one Analyze action, because BookNLP needs no settings and the choice belongs at the action point rather than in sub-tabs; the LLM expander holds exactly a QA toggle defaulting on and a streaming toggle defaulting off. Merge voting stays a fixed internal constant with no UI.

## Considered Options

- Book/LLM sub-tabs on the analysis stage: rejected, they split one button's context across two panes while BookNLP needs no settings.
- Exposed voting constants and retry/reasoning dials: rejected, tuning votes never beat tuning prompts and every extra dial is a future deletion.

## Consequences

- Review, merge, planning, snapshot, and cast take either source unchanged through the shared span seam.
- QA runs by default with the draft standing on QA failure; streaming stays off unless the toggle says otherwise.
