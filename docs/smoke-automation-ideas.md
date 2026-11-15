# Smoke automation ideas

A temporary working note kept for review and then deleted.

## Capture

1. A run has no visual proof of the WPF surface: `PrintWindow` returns a blank client area, so the evidence is element screenshots and JSON only. A real capture path (RenderTargetBitmap from inside the app, DWM thumbnails, or Desktop Duplication) would let a run keep a browser-readable picture of the dock and the receipt.

## Reachability and input

2. Plain containers (`Border`, `Grid`, `ContentControl`) have no automation peer, so an AutomationId on one is silently dead. A harness self-check that asserts every declared AutomationId resolves would have caught that before a live run.

3. Posted chords can be dropped while the UI thread is busy. The screen-gesture flow now re-sends each chord until its marker shows and records the attempt count; the dock toggle and the Ctrl+O paths should use the same helper.

4. WPF command requery makes a button's UIA `IsEnabled` lag the view-model gate. The Analyze-gate read had to move to the page where the button renders.

5. `AutomationProperties.Name` overrides a TextBlock's text and does not clear itself. A settled-state read must clear the name (the fix here) or read TextPattern.

## Evidence and recording

6. The shared evidence directory accumulates screenshots and worker JSON across runs under fixed names, so an old run's files can be mistaken for the current one. Per-run subdirectories would remove that ambiguity.

7. `BookAnalysis` is minutes-scale and still unproven, with no sample or mutation. A `-Record` mode that emits the sample and the one-field mutation from the run would close the chain's gap without hand-writing evidence.

8. The app composes the data root as configured, so a forward-slash data root yields a mixed-separator receipt path. Normalizing at the point the path is composed (or in the receipt formatter) would remove the mixed output.

9. `Read-BottomStatusText` and `BottomStatusLine` still appear in the casting and Edge flows after the bottom strip was removed. A grep gate for removed AutomationIds, or a harness check that each flow names only shipped ids, would surface that debt.

10. Committed samples do not re-run, so a product gate change (the Randomize static-voice rule) left `CastingAutomatic`'s sample describing behavior that no longer exists. A recorded-sample date check against the code that shapes it would name the stale ones.

## Runtime

11. A full BookAnalysis pass takes about 5-6 minutes on this machine, dominated by the real analysis. A cached analysis result (one fixture's committed result) would cut the loop cost for UI-only iterations without weakening the one live analysis proof.
