# Sky Pride 051 fixture — held-out control, never a tuning target

Hand adjudication of chapter 51 of *Sky Pride* (18,260 characters of paragraph
text, 86 paragraphs, 77 dialogue quotes) plus the single-chapter EPUB built from
it. Per ADR-0071 this chapter is the **control**: prompt iteration never touches
it; once a fix-up shape lands, it proves that shape once against the fix-up net.
Tuning against it spends the only overfit guard.

## Contents

- `sky051.epub` — single-chapter fixture EPUB (the source chapter's paragraphs,
  verbatim, in source order).
- `adjudication.md` — quote-by-quote ground truth
  (T = Tian Zihao, H = Hong, L = Liren, W = Brother Wang, S = Sister Su,
  A = Martial Aunt Mei, M = Ming Yu).
- `quote-keys.txt` — one `index<TAB>substring` line per quote; every substring
  occurs exactly once in the chapter's paragraph concatenation.

## Source

Built from `R:\media\audiobooks\Sky_Pride\Sky_Pride_volume_01_to_07.epub`, spine
document `OEBPS/Text/0219_Chapter_51-_The_Daoists_Return_to_Simplicity.xhtml`
only, opened read-only. No other chapter was loaded or copied. Paragraph text is
the source `<p>` content in source order with inline `<span>`/`<em>` wrappers
dropped; nothing else was normalized, so the importer text must equal the
paragraph concatenation exactly or the quote indices in `adjudication.md` drift.
The book itself is external and is not committed.

## Counts

- 86 paragraphs, 18,260 characters of paragraph text.
- 77 dialogue quotes, indices 0–76.
- Per-speaker totals: T = 34, H = 24, L = 6, W = 7, S = 3, A = 2, M = 1.
- The chapter introduces Brother Wang's group (Su, Mei, Ming Yu), so the speaker
  key is wider than the Tian/Liren/Hong core.
- Every dialogue quote is closed with `”` except [51], whose source paragraph
  closes with a straight ASCII `"`; that paragraph is kept verbatim.

## Control role (ADR-0071)

- Training chapters: `tests/fixtures/real-book-243/` (real 243) and the
  Archmage-158 training fixture.
- Control chapter: this fixture. Held out of every prompt/parameter iteration,
  then run once against the landed fix-up net to prove it generalizes.
- If the control fails the net, fix the shape on the training chapters; never
  adjust this fixture or the prompt against it.

## Scoring

`adjudication.md` is the scorer: each quote index maps to exactly one speaker, so
recall = fixed-or-real errors over known truth, and any kept correction naming a
different roster id than the table is a wrong-code error. Compare against the
`quote-keys.txt` substrings to locate quotes in the analyser's output.

## BookNLP row names

The analyser emits its own row labels from the character names it detects, so the
row names are unknown until the first analysis run on this fixture. Map those
rows onto the letters above only after that run; never rename the ground truth
to fit a row.
