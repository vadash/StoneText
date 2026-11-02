# Portable assembly trusts the release folder and owns its config

`Invoke-Portable` used to refuse a release whose file count or byte total drifted from
`bundle-manifest.json`. A smoke run rewrote the release's `config.json` with a development
`data_root`, and the 67-byte drift blocked a bundle build whose shipped bytes were otherwise fine.
The manifest-totals gate is dropped: any release that carries a manifest is assemblable, differing
DLL bytes included. The manifest keeps one job, naming the version for the folder; the bundle's
`config.json` comes from the application's shipped sample with an empty `data_root` (the assembly
refuses a non-empty one), so the release's copy can never reach a user. Assembly stages the
hard-linked tree, verifies it against the release that exists now, clears the whole portable root
through `Remove-BuildChildren`, and moves the staged bundle into place.

Publish remains the only place a release is checked against its manifest, so a stale, mutated, or
partially copied release can become a bundle. The hard-link pass still fails on a missing source
file, the portable-versus-release totals catch a dropped link, and a mismatch names the changed,
extra, and missing paths. Exempting only `config.json` still blocks on a stale release for no user
gain; comparing path sets misses a same-count byte change. A failed assembly keeps the previous
bundle, since the clear is the guarded pass the build-clear self-test proves.
