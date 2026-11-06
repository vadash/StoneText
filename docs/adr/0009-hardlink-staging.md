# Stage immutable bundle assets as hard links, not copies, junctions, or symlinks

The portable bundle carries a multi-gigabyte worker runtime and model tree, so a copy adds a second or third copy. Assemble hard-links those trees from `.work/cache/worker` and copies the remaining files: one stored file with several names keeps the bundle a real tree while holding the bytes once, and hard links need no administrator, being no reparse point.

A junction needs no administrator but `Get-ChildItem -Recurse` does not enter it, so a recursive copy sees an empty tree, and an archive stores the link, not the bytes; a symlink needs administrator and stores the same way. A direct cache path couples the bundle to the build cache and breaks relocation; a copy is correct but costs the disk this decision exists to save.

Link only from a source that is immutable or rebuilt by delete-and-replace: the worker runtime resolves into a fresh tree under `.work/scratch/tmp` that replaces the vendor cache in one move, so no writer holds a path inside. Wipe the bundle before linking, keep cache and bundle on one volume, and make a failed hard link a named failure rather than a fallback copy.

Clearing the cache does not delete the bundle's linked bytes, and hard links save build disk, not archive size; a rebuild briefly holds the new vendor tree beside the old.
