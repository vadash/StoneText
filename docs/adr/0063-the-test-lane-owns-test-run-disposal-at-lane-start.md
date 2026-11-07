# The test lane owns test-run disposal at lane start

Per-test teardown races under parallel xunit against the shared `TestRunRoot`, and an in-tree count showed 58,431 orphan case dirs with no deleter. `Invoke-Test` wipes `scratch/test-run` and `tmp/test` at lane start through the existing `Remove-BuildChildren` pass, so failing-run evidence survives and growth is bounded to one run.

## Consequences

`_wpftmp` keeps its `Directory.Build.props` exemption and is pruned by pattern only, never by a `bin` wipe. Cache roots stay never-delete under trust-the-cache; full reclaim stays "delete `.work`". The five zero-hit legacy paths list once as retired.
