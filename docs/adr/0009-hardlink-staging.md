---
status: accepted
date: 2026-10-30
---

# Stage immutable bundle assets as hard links, not copies, junctions, or symlinks

The release is about 4 GB, and the worker bundle is nearly a second release. Copying the bundle into the release doubles the largest tree, and copying the pinned downloads into the bundle adds a third copy. The build stages the BookNLP checkpoints and Hugging Face snapshot files from `.work/cache/downloads`, the worker runtime from `.work/scratch/worker-bundle`, and the remaining trees as copies. A hard link gives one stored file several names, so the release stays a real tree while the build holds the bytes once. Hard links need no administrator, because they are not reparse points.

The same worker-bundle links serve both `build/Invoke-Build.ps1` and `build/Invoke-Checks.ps1 -Mode Publish`; Publish adds the links into the release.

The alternatives do not meet both goals. A junction needs no administrator, but `Get-ChildItem -Recurse` does not enter it, so the bundle manifest and the release verifiers see an empty tree, and an archive stores the link rather than the bytes. A symbolic link needs administrator or Developer Mode and has the same archive problem. A direct cache path makes the release depend on the build cache and breaks relocation. A plain copy is correct but costs the disk this decision exists to save.

Three rules keep the links safe. Link only from a source that is immutable or rebuilt by delete-and-replace: the downloads cache writes through a `.part` file and a move, and the worker bundle is rebuilt from empty trees. A worker runtime resolves into a fresh `.work/scratch` tree that replaces `.work/cache/vendor/<runtime>` in one move, so the cache tree is immutable by construction: no writer ever holds a path inside it. The bundle's runtime packages link from that cache tree, and the release still links from the bundle. The swap drops the staged bundle runtime first, so a rebuild can never leave a reusable bundle that links the old tree. The scratch root and the cache root share one work root, so the move is a rename. Delete the release's `runtime/` and `models/` before linking, so no copy is overwritten through a shared file. Keep the cache root and the release on one volume; a failed hard link is a named failure, not a fallback copy. The staging step refuses any reparse point under the release and checks that every linked file reports `LinkType=HardLink`.

Consequences: clearing the cache does not delete the release's bytes, because the release holds its own names for them. The release remains archive-transparent: a zip or 7z stores ordinary files. Hard links save build disk use, not archive size; the portable archive still carries the full bundle. A rebuild briefly holds the new vendor tree beside the old one, and a cache from before this change keeps the packages pip wrote in place at the vendor root until a forced clear.
