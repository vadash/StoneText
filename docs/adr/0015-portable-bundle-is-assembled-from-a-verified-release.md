# A portable bundle is assembled from a verified release by hard link

Publish stages `.work/scratch/release/StoneText-win-x64`, and the user zips and distributes that
folder. A second 15.7 GB copy on one disk is waste, so `build/Invoke-Portable.ps1` assembles
`.work/portable/StoneText-<version>-win-x64` by hard-linking every file from the release folder,
and Publish now clears its release folder before `dotnet publish`, which makes that folder a
delete-and-replace source as ADR-0009 requires. The portable bundle therefore costs no second copy
of the bytes, and a later publish cannot mutate a shipped tree: it deletes names, while every name
the portable tree holds keeps its own link.

The bundle also had to run from any path, so the shipped empty `data_root` now means the `data`
folder beside the executable, created on first start; a non-empty value keeps the absolute-path
rule. The bump to 3.0.0 leaves `schema_version` at 3, because the shipped `config.json` bytes do
not change.

## Consequences

- `.work/portable` is a third work root, deleted by a default `Clear-Work.ps1` with the scratch
  root, because it is derived and one publish rebuilds it.
- Both trees sit under `.work` on one volume, so every link is same-volume; a cross-volume
  destination fails by name rather than silently copying.
- The portable folder is not a second staging implementation: it carries exactly the files the
  bundle manifest verified, and the totals comparison proves nothing was dropped.
