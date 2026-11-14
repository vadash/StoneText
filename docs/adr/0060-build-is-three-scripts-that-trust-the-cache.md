# The build is three scripts that trust the cache

Re-verifying every pinned byte by SHA-256 and proving every release by a manifest made a one-line C# change cost a 20-minute publish plus an 8-minute portable assembly, and both timed out repeatedly. The build is now three scripts: `Invoke-Fetch` materializes each fetch unit under `.work/cache` once and skips a unit whose `.ready` marker exists, `Invoke-Assemble` hardlinks the cache's large trees into `.work/portable/StoneText-win-x64` and then calls `Invoke-Publish`, which writes the published application over them. There is no release folder, no staging move, no manifest, no hash, no size pin, and no version gate; a child's exit code and one artifact existing per script are the only checks, and any suspected corruption is answered by deleting `.work`.

## Status

Accepted. Supersedes ADR-0015, ADR-0024, ADR-0056, ADR-0057, ADR-0058, and ADR-0059; those six files were deleted by this decision, which restates them in full. It also supersedes the hash-verification half of [ADR-0012](0012-runtime-components-are-built-here-and-pinned-by-url.md).

## Consequences

A rebuilding Assemble wipes `.work/portable` whole, so exactly one bundle folder exists. The bundle folder carries no version, so a version bump publishes without a relink; the worker time, the pins time, and the cache generation still force one. The assemble marker lives beside the bundle, never inside it, so a zip cannot ship it. The marker records those three stamps and no version; a change in any of them forces the relink, so a changed worker source cannot ship under a skipped assemble. The pre-push hook runs the tests only when that marker exists; otherwise it prints a skip line and exits 0. Publish's own output supplies `config.json` and Assemble creates an empty `data/`, so no configuration step remains. Every download retries five times with a three-second delay and `--retry-all-errors`.
