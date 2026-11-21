# Logging and activity: the log is forensic, Activity is for the user

Logs live under `<DATA>/logs`, not beside the executable: the application folder is pristine and may be unwritable, while the data root is the one folder the app owns. A startup that fails before the data root is usable writes its one fatal line beside the executable. Serilog writes one daily file, UTF-8 without a BOM, flushed per event, keeping 7 files and 7 days; retention runs when the sink opens the day's file, so no startup sweep exists. `log.level` is a required schema-5 setting with no hidden default, because a missing level would let the same configuration mean different things on different machines.

Activity is a separate user-facing stream: an in-memory log of work-in-flight and finished facts, kept for the session and grouped by run. The dock renders that stream and never parses the daily log, which stays a forensic record with ids and stack traces. The Activity dock is the only live status: the bottom strip, page progress blocks, and analysis log lines are gone; a page keeps its action, gate, and local failure, and a long run ends with a receipt naming the output folder. The dock's exact sizes and visual treatment live in [DESIGN.md](../../DESIGN.md).

The file always keeps information and above: the configured level only adds debug verbosity, so a quiet configuration still leaves a forensic trace of runs like voice transcription. The Activity dock opens on the Problems filter for the same reason: the daily file carries the full story, the dock leads with warnings and errors, and the toggle restores everything.

## What each level carries

`log.level` accepts `error`, `warning`, `info`, and `debug`. Error, Warning, and Info are aliases for the Information floor, because the file keeps information and above regardless; Debug adds debug detail. The enum is not a four-way filter, and the startup Information line names the real floor and the configured level.

Information is the lifecycle trace: one start line and one end line per run, the entry and exit of each conversion phase, instant writes, worker spawn and exit. Each line carries the duration, ids, book stem, counts, provider set, model and runtime revisions, output policy, and paths the reader needs. A failure line replaces the operation's end line rather than standing beside it. A run that writes one line per chunk at Information has buried its own story.

Debug carries the per-chunk, per-part, and per-clip detail, retries, and non-empty worker stderr. A worker failure's stderr tail appears once, in the failure event that owns it.

A catch that changes behaviour logs once with its exception, at the layer that created the failure or holds the most context, and logs the exception object where one is available. Expected degradation is a Warning; an unexpected failure is an Error; a user-requested cancellation is neither. A UI catch renders and logs only an exception that escaped unlogged.

The settled noise cuts: the duplicate transcription completion line is gone; voice paths are Debug; one voice review batch writes one Information line; clip loudness degradation is a Warning, not an Error; pop-kept chunks write one Debug line each and one Warning summary per run.

The file log may carry full local paths and book, character, and voice names. No online API key reaches any log.

## Activity warnings

Activity stays a manual, user-facing stream and never the daily file's echo. The Problems filter keeps Warning and Error. A Warning states a degraded fact the run continued past, which the user can act on or must know; it names no id, service, path, or stack. A user-actionable warning writes both the file log and the Activity row; a diagnostic warning writes neither. The opening Warning set is fallback voices covering chunks, a preview warm-up that skipped voices, a catalog refresh that kept the last catalog, and a cleanup that stayed pending. An Error remains a failed user action. A Warning never expands a collapsed dock, and only an Error does.
