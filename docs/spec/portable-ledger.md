# StoneText portable assembly ledger

Settled decisions for the portable-bundle assembly change. Each entry records the question, the
answer, the reason, and what it unblocked.

## The ask

1. Lower the portable release restriction once and for all; differing DLL bytes are acceptable.
2. Clean `.work/portable` when a new portable bundle is built.
3. The clean must have a safety check and must never wipe a user drive.

## Round 1

**Q1 — What is lowered.** Keep the release totals exact, exempt only `config.json`, compare path
sets, or remove the check.
Answer: remove the release-versus-manifest totals check. Different DLL bytes are acceptable.
Reason: KISS; the release is disposable and the manifest is no longer the portable's authority.
Unblocked: the portable integrity question and the manifest role.

**Q2 — Smoke contamination.** The smoke harness writes `config.json` into the shared release.
Answer: open. The current portable copies the release config, which is the source of the 67-byte
mismatch. The user asked what else is needed; the answer is to copy the shipped source template
instead, after which the smoke mutation cannot reach the bundle.
Unblocked: the config-source question.

**Q3 — Clear scope.** Only the target version folder, or the whole portable root.
Answer: clear the whole `.work/portable` root, every version folder. Cache and scratch stay.
Reason: the root is derived state and the next assembly rebuilds the one bundle it ships.
Unblocked: the clear-timing question.

**Q4 — Clear safety.** Raw `Remove-Item` or the guarded clear.
Answer: reuse the guarded clear (`Assert-BuildClearTarget` plus the robocopy mirror delete).
Reason: one clear implementation and one guard whose self-test refuses a drive, the repo root,
`.work`, an outside path, and a reparse point.
Unblocked: the clear-timing question.

**Q5 — Clear timing.** Clear first, or stage and swap.
Answer: stage the hard-linked bundle, verify it, then clear the root and move the staged bundle
into place.
Reason: a failed run keeps the previous bundle.
Unblocked: the final assembly sequence.

**Q3/Q5 reconciliation:** one clear, at swap time. Q3 names the scope, Q5 names the moment; there
is no second clear and no target-version wipe.

**Q6 — Mismatch diagnostics.** Name the changed, extra, and missing paths on a totals failure.
Answer: yes, capped, on the remaining portable-versus-release check.
Reason: the unnamed 67-byte delta caused this round.
Unblocked: the integrity-check question.

## Round 2

**Q1 — The one check kept.** Drop every check, or keep a portable-versus-release check.
Answer: measure the release once, exclude `config.json` on both sides, link, then measure the
portable tree and compare counts and bytes. It accepts any release bytes and does not read the
manifest totals.
Reason: it catches a dropped link, which the hard-link pass cannot otherwise prove.
Unblocked: the diagnostics question.

**Q2 — Config source.** Release copy or shipped sample.
Answer: copy `src/StoneText.App/config.json`, parse it, refuse a non-empty `data_root`, then clear
`data`. No smoke-harness change: the portable no longer reads the release config.
Reason: the release copy is the file the smoke rewrites; the sample guarantees the portable data
folder.
Unblocked: the manifest role.

**Q3 — One clear at swap time.** The scope from round 1 and the moment from round 1 Q5.
Answer: stage the hard-linked bundle under the harness temp, verify it, clear the whole portable
root through the guarded clear, then move the staged folder into place. No target-version wipe.
Reason: the old bundle survives a failed run, and there is exactly one clear.
Unblocked: the final assembly sequence.

**Q4 — Manifest role.** Totals authority or version marker.
Answer: `bundle-manifest.json` only proves a completed publish exists and supplies `app.version`.
Reason: Publish writes it last; the portable no longer compares its totals.
Unblocked: the assembly preconditions.

**Q5 — Diagnostics.** Name the mismatching paths.
Answer: on the portable-versus-release mismatch, name changed, extra, and missing paths, capped,
with both sizes for changed files, excluding `config.json`.
Reason: the unnamed 67-byte delta cost three runs.
Unblocked: the assembly error path.

**Q6 — Guarded clear.** New delete path or the existing clear.
Answer: `Remove-BuildChildren -Root $layout.Portable`, whose guard the build-clear self-test
already proves; no duplicate guard test.
Reason: one clear implementation and one proven refusal set.
Unblocked: the sign-off checklist.

