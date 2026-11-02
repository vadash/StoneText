# Architecture decisions

One file per decision, numbered from 0001, never renumbered and never deleted while its successor does not fully restate it. Titles are the decision; each record carries only the trade-off a future reader would otherwise re-litigate.

| ADR | Decision | Status |
| --- | --- | --- |
| [0001](0001-wpf-with-isolated-python-workers.md) | WPF with isolated Python workers | accepted |
| [0002](0002-prove-each-rule-once.md) | Prove each rule once, in the layer that can see it | accepted |
| [0003](0003-one-pinned-formatter-per-language.md) | One pinned formatter and linter per language, run offline from the work root | accepted |
| [0004](0004-powershell-7-is-the-only-host.md) | PowerShell 7.4 is the only host, and the build tooling stays Windows-only | accepted |
| [0005](0005-build-tooling-is-flat-dot-sourced-parts.md) | Build tooling is flat dot-sourced parts, not modules | accepted |
| [0006](0006-child-scheduling-class-before-resume.md) | A child's scheduling class is applied and read back while the child is still suspended | accepted |
| [0007](0007-native-format-is-provider-data.md) | A provider's native format is provider data, not conversion configuration | accepted |
| [0008](0008-preview-decodes-through-ffmpeg-and-plays-through-the-wave-device.md) | Preview decodes through the bundled FFmpeg and plays through the wave-output device | accepted |
| [0009](0009-hardlink-staging.md) | Stage immutable bundle assets as hard links, not copies, junctions, or symlinks | accepted |
| [0010](0010-sdk-floor.md) | Require any .NET 10 SDK at or above the tested floor | accepted |
| [0011](0011-cuda-is-the-only-gpu-backend.md) | CUDA is the only GPU backend, and Vulkan is not planned | accepted |
| [0012](0012-runtime-components-are-built-here-and-pinned-by-hash.md) | A runtime component with no upstream build is built by this repository's CI and pinned by hash | accepted |
| [0013](0013-phonon-keeps-one-pinned-child-per-chunk.md) | Phonon keeps one pinned child per chunk, not a resident worker | accepted |
| [0014](0014-cuda-providers-declare-their-own-compute-capability-floor.md) | A CUDA provider declares its own compute capability floor | accepted |
| [0015](0015-portable-bundle-is-assembled-from-a-verified-release.md) | A portable bundle is assembled from a verified release by hard link | superseded by ADR-0024 |
| [0016](0016-custom-voices-live-under-the-data-root.md) | Custom voices live under the data root, not the application folder | accepted |
| [0017](0017-light-look-is-fluent-pinned-light.md) | The light look is the built-in Fluent theme pinned Light | superseded by ADR-0023 |
| [0018](0018-only-third-person-singular-pronouns-count-as-evidence.md) | Only he/him/his and she/her count as casting evidence | accepted |
| [0019](0019-randomize-is-a-recorded-cast-round.md) | Randomize is a recorded cast round | superseded by ADR-0021 |
| [0020](0020-preview-audio-is-cached-under-the-data-root.md) | Preview audio is cached under the data root as derived data | accepted |
| [0021](0021-randomize-fills-fallback-rows-only-when-needed.md) | Randomize is a recorded cast round that fills fallback rows only when needed | accepted |
| [0022](0022-failed-and-destructive-actions-stay-in-the-window.md) | A failed or destructive action stays in the window | accepted |
| [0023](0023-dark-is-the-default-theme-with-a-toggle-to-light.md) | Dark is the default theme, and a toggle selects Light | accepted |
| [0024](0024-portable-assembly-trusts-the-release-folder.md) | Portable assembly trusts the release folder and owns its config | accepted |

When a decision is replaced, set `status: superseded by ADR-NNNN` in its frontmatter. If the successor restates it in full, retire the old file and add its number and title to the table below.

## Retired

None yet. A retired number is never reused; the next number is one past the highest in use here or in the table above.
