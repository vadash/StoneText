# One Activity dock owns in-flight status

Three surfaces restated each live run, and the Book log could not be scrolled, copied, or kept after
the run. The window now has one Activity dock under the work area — 36px collapsed, 200px expanded,
13px facts with timestamps, a 2px progress track, the current stage and elapsed time, and the
BookNLP worker's memory and CPU while offline analysis runs — and its header is the only live
status. The bottom strip, both page progress blocks, and `AnalysisLogLines` are removed; the page
keeps its action, gate, and local failure, and a long run ends with a receipt naming the output
folder, while a right panel or a separate log window was rejected because width is the picker's
scarce dimension and a separate window hides and steals focus.
