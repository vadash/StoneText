# Online analysis copies the edgetts LLM surface one to one

The LLM never emits source offsets, so sentence-index codes are why that pipeline works; block sizes, overlap width, and splitter caps were tuned inside those prompts and retuning them is retuning the prompts. The adapter owns offsets by tracking start and end per sentence line and mapping indices after QA, and our existing client stays the transport.

## Considered Options

- Span-native prompts asking the model for character offsets: rejected, it cannot emit them and the sentence-code indirection is the proven shape.
- Rewriting extract or assign rules for StoneText taste: rejected, the clean Hundred Reigns run is evidence for the rules as written.

## Consequences

- System and Protagonist stay ordinary characters through Review and casting; merge absorbs them by its proper-name-first ordering, and a stranded row is hand-merged like any other.
- Extract gender passes through untouched because the same-gender merge gate depends on it.
