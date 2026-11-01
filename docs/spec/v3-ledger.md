# Portable release and v3 ledger

Settled decisions for the 3.0.0 portable release, the v3 spec, and the custom-voice boundary.
Each entry records the question, the answer, the reason it holds, and what it unblocked. The spec
is synthesised from this file, so a decision that is not here is not settled.

## Round 1

**Q1 — Portable bundle vs Release folder.** The glossary said the portable bundle *is* the release
folder, but the new script produces a second folder for zipping.
Answer: split the terms. *Release folder* is Publish's disposable staging output; *Portable bundle*
is the assembled distribution folder rebuilt from a verified release.
Reason: one word per concept, and the two have different lifetimes.
Unblocked: Q2, Q3, Q5, Q9.

**Q2 — Where the portable folder lives.** `.work/portable` breaks the two-root containment rule.
Answer: `.work/portable` becomes a documented third root, deleted by a default `Clear-Work.ps1`
because it is derived.
Reason: a stable path makes zipping reliable; the artifact stays rebuildable, so containment stays
honest.
Unblocked: Q3, Q9.

**Q3 — Zip shape and name.** One versioned folder or a folder plus a version file.
Answer: one folder named `StoneText-<version>-win-x64`, no extra files.
Reason: the name carries the version; docs stay in the repository.
Unblocked: Q7.

**Q4 — Running on another machine.** `config.json` requires a non-empty absolute `data_root`, so a
staged bundle cannot start.
Answer: an empty `data_root` means `<app>/data`, created on first start; a non-empty value keeps
today's absolute rule.
Reason: the folder runs from any path and the user zips before first run.
Unblocked: Q8.

**Q5 — Hardlink source.** ADR-0009 permits a link only from immutable or delete-and-replace bytes.
Answer: Publish clears its release folder before `dotnet publish`, making it delete-and-replace;
the portable script links release → portable and refuses a release whose manifest does not verify.
Reason: one staging implementation, and a later publish cannot mutate the shipped tree.
Unblocked: Q9.

**Q6 — What "sync custom voices" means.** Curated voices, user voices, or both, and where user
voices live.
Answer: both, with one merge rule. App-folder catalogs stay read-only shipped rows (`BuiltIn:
true`); user voices live under `<data>/voices/<provider>/` (`BuiltIn: false`); a provider's package
revision hashes both.
Reason: an upgrade by unzipping the portable folder can never delete a user voice.
Unblocked: the custom-voice term and ADR-0016.

**Q7 — Version single source.** Where 3.0.0 is written and where it shows.
Answer: `<Version>3.0.0</Version>` in `Directory.Build.props`; read from the shipped executable
into `bundle-manifest.json`; window title `StoneText 3.0.0`; portable folder name.
Reason: one editable number, and every surface is derived from the bytes that shipped.
Unblocked: none.

**Q8 — v3 spec rewrite.** How dense the spec is.
Answer: a one-page v2-style brief: what v3 adds, environment, distribution, what is not in v3, and
the state line; the benchmark argument shrinks to one sentence.
Reason: v1 and v2 already carry the detail; v3 states what changed.
Unblocked: none.

~~**Q9 — Verification budget.** How much the portable script checks.~~
~~Answer: require the release and its bundle manifest, re-run `Assert-BundleManifest` once, link
every file, then compare file and byte totals against the manifest. No offline-network simulation,
no application launch, no `-SkipVerify`.~~
Struck: measured on this host, the run took 670 s, of which `Assert-BundleManifest` alone was
319 s; the full re-hash re-proves Publish's own job and breaks the ten-minute run rule. Q10
replaces it.

**Q10 — Verification budget, after the measurement.** What the portable script proves about the
release.
Answer: require `bundle-manifest.json`, compare the release's file count and bytes against the
manifest's recorded totals, link every file, then compare the portable tree the same way. No
content re-hash, no offline-network simulation, no application launch, no `-SkipVerify`.
Reason: the comparison catches a missing, extra, or truncated file in either tree in seconds,
which is the failure this script can cause; Publish hashed the bytes before it exited. The rerun
took 392 s with the linking pass dominating.
Unblocked: none.
