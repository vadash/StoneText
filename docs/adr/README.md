# Architecture decisions

One file per decision, numbered from 0001, never renumbered and never reused. The title is the decision. A record is accepted unless its first line after the title says `Superseded by` or `Superseded in part by`; git history is the date. Each record keeps only the trade-off a future reader would otherwise re-litigate.

A superseded record is trimmed to its title and one line naming the successor. When the successor restates it in full, delete the file and record its number under Retired.

Superseded, file kept as a one-line stub: 0017 → 0023; 0019 → 0021 → 0043; 0035 → 0044.

Retired by [0060](0060-build-is-three-scripts-that-trust-the-cache.md), file deleted because the successor restates it: 0015, 0024, 0056, 0057, 0058, 0059.

A retired number is never reused; the next number is one past the highest in use.
