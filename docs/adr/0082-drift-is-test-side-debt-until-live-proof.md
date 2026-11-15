# Drift is test-side debt until live-against-live proof

When a committed smoke sample or verdict criterion stops matching the live app, the test side (fixture modes, flows, samples, criteria) bends first and the product changes only when live-against-live evidence indicts it; each drift gets a live repro before any fix, and a criterion change always ships with its re-recorded sample, because a half-migration greens the replay suite while breaking the live run.
