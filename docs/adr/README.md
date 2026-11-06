# Architecture decisions

One file per decision, numbered from 0001, never renumbered and never reused. The title is the decision. A record is accepted unless its first line after the title says `Superseded by`; git history is the date. Each record keeps only the trade-off a future reader would otherwise re-litigate.

A superseded record is trimmed to its title and one line naming the successor. When the successor restates it in full, delete the file and record its number and title under Retired.

| Superseded | By |
| --- | --- |
| [0017](0017-light-look-is-fluent-pinned-light.md) | [0023](0023-dark-is-the-default-theme-with-a-toggle-to-light.md) |
| [0019](0019-randomize-is-a-recorded-cast-round.md) | [0021](0021-randomize-fills-fallback-rows-only-when-needed.md) |
| [0021](0021-randomize-fills-fallback-rows-only-when-needed.md) | [0043](0043-randomize-casts-characters-and-static-voices-are-manual.md) |
| [0035](0035-one-accent-per-theme-used-as-a-fill-and-a-line.md) | [0044](0044-selection-is-a-fill-and-focus-is-keyboard-only.md) |

Retired by [0060](0060-build-is-three-scripts-that-trust-the-cache.md); the successor restates each in full and the file is deleted:

| Number | Title |
| --- | --- |
| 0015 | A portable bundle is assembled from a verified release by hard link |
| 0024 | Portable assembly trusts the release folder and owns its config |
| 0056 | Portable uses the source version and publish is rare |
| 0057 | Three build scripts plus the harness |
| 0058 | Fast verify is one size-plus-mtime pass over the release |
| 0059 | Ship cleans staging trash and never touches the cache |

A retired number is never reused; the next number is one past the highest in use.
