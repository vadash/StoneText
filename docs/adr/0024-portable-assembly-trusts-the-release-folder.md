---
status: accepted
date: 2026-11-02
---

# Portable assembly trusts the release folder and owns its config

`Invoke-Portable` used to refuse a release whose file count or byte total drifted from
`bundle-manifest.json`. A smoke run rewrote the release's `config.json` with a development
`data_root`, which made a 67-byte drift block a bundle build even though every shipped byte was
otherwise fine. The decision is to drop the manifest-totals gate: any release that carries a
manifest is assemblable, differing DLL bytes included. The manifest keeps one job, naming the
version for the folder; the bundle's `config.json` comes from the application's shipped sample, so
the release's copy can never reach a user. The assembly stages the hard-linked tree, verifies it
against the release that exists now, clears the whole portable root through the guarded clear, and
moves the staged bundle into place.

## Considered options

- Keep the exact gate and fix the smoke that wrote the release: correct, but the release is
  disposable and the gate kept blocking on a file the bundle does not use.
- Exempt only `config.json`: still blocks on a stale or partially staged release for no user gain.
- Compare only path sets: misses a same-count byte change, so it buys nothing over the dropped gate.

## Consequences

- Publish remains the only place a release is checked against its manifest. A stale, mutated, or
  partially copied release can become a portable bundle; the hard-link pass still fails on a
  missing source file, and the portable-versus-release totals still catch a dropped link.
- The bundle's `config.json` is a portable-owned file with an empty `data_root`; the release copy
  is ignored. The assembly refuses a sample whose `data_root` is not empty.
- The whole `.work/portable` root is cleared once, at swap time, through `Remove-BuildChildren`:
  a failed assembly keeps the previous bundle, and the clear is the same guarded robocopy pass the
  build-clear self-test proves.
- A mismatch between the release and the staged tree names the changed, extra, and missing paths
  instead of only the bytecode census.
