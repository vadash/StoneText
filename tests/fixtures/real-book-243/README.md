# Real book 243 fixture — manual probe, never a gate

Hand adjudication of chapter 243 of *The Hundred Reigns* (18,510 chars,
105 paragraphs, 117 dialogue quotes) plus the single-chapter EPUB built from it.
Used to measure real BookNLP errors and real LLM fix-up recall against known truth.

## Contents

- `real243.epub` — single-chapter fixture EPUB (paragraphs from the book text).
- `adjudication.md` — quote-by-quote ground truth (S = Simon, M = Magda, C = Jym Coil).

## Run the error-profile probe

Needs the fetched model cache (`build/Invoke-Fetch.ps1`) and minutes on CPU
(big model, no GPU path in tests). The test skips silently unless armed:

```powershell
$env:STONETEXT_RUN_REAL_BOOK_243='1'
pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass `
  -File build/Invoke-Test.ps1 -Slow -Filter 'FullyQualifiedName~RealBook243ErrorProfile'
Remove-Item Env:STONETEXT_RUN_REAL_BOOK_243
```

Without the variable the test returns immediately, so default-tier and `-Slow`
runs stay green on machines without the book or the cache.
`build/Invoke-Test.ps1` owns deadlines (child 30 min, lane 30 min); keep the run
on a background console, never in the foreground.

## Run the LLM fix-up against it (scratch)

No committed test drives the LLM pass — keys live in the repo-root `.env`,
never in fixtures. Probe pattern (scratch only, under `.work/scratch/`):

1. Import `real243.epub` through `BookWorkflow` with the real analyzer
   (same `RealAnalyze` shape as the probe test), run Review merge.
2. Drive `VoiceFixPass` over the planned blocks with the live `.env` entry.
3. Score accepted corrections against `adjudication.md` (fixed / missed / wrong-code).

The adjudication table is the scorer: every quote index maps to one speaker,
so recall = fixed injections—or real errors—over known truth, and any kept item
naming a different roster id than the table is a wrong-code error.
