# Archmage 158 fixture — training chapter

Hand adjudication of chapter 158 ("Foresight") of *New Life As A Max Level
Archmage* (14,250 chars, 99 paragraphs, 83 dialogue quotes) plus the
single-chapter EPUB built from it. Training material for voice fix-up prompt
iteration; `skypride-051` is the held-out control and must not be used for
tuning (`docs/adr/0071`).

## Contents

- `arch158.epub` — single-chapter fixture EPUB (the source spine document's
  paragraphs, in order; title metadata `Arch158`).
- `adjudication.md` — quote-by-quote ground truth (V = Vivi/Vivisari,
  C = Cinereus, the Dragon King).
- `quote-keys.txt` — one `index<TAB>substring` per adjudicated quote. Each
  substring occurs exactly once in the chapter; a scorer matches a dialogue
  segment to the quote whose key it contains.

## Scorer contract

Mirrors `RealBook243ErrorProfile`:

1. Import `arch158.epub` with the real analyzer, read the analysis snapshot.
2. Build `VoiceFixSegment`s and keep `IsDialogue`.
3. For each dialogue segment, find the adjudicated quote whose
   `quote-keys.txt` substring the segment text contains; that quote's table
   letter is the expected speaker. Narrator gaps carry no key and are not
   scored.

The canon map is not committed here. It is filled at analysis time: alias rows
(Vivi/Vivisari → V, Cinereus/Dragon King → C) plus the biggest-`Unknown` row
resolved to the speaker the run decides. BookNLP's row display names for this
book are unknown until the first analysis run, so the map is re-derived per
run, never hard-coded.

## Role in the split

Per `docs/adr/0071`: `real-book-243` and `archmage-158` are training chapters
(prompt iteration may tune against them); `skypride-051` is the control and
stays untouched until a prompt shape lands, then proves it once.
