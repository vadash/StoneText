# Stage immutable bundle assets as hard links, not copies, junctions, or symlinks

The release is about 4 GB and the worker bundle nearly a second, so a copy adds a second or third copy. The build stages the downloads cache and the worker bundle by hard link and the remaining trees as copies: one stored file with several names keeps the release a real tree while holding the bytes once, and hard links need no administrator, being no reparse point.

A junction needs no administrator but `Get-ChildItem -Recurse` does not enter it, so the manifest sees an empty tree, and an archive stores the link, not the bytes; a symlink needs administrator and stores the same way. A direct cache path couples the release to the build cache and breaks relocation; a copy is correct but costs the disk this decision exists to save.

Link only from a source that is immutable or rebuilt by delete-and-replace: the downloads cache writes through a `.part` file and a move, and the worker runtime resolves into a fresh `.work/scratch` tree that replaces the vendor cache in one move, so no writer holds a path inside. Delete the release's `runtime/` and `models/` before linking, keep cache and release on one volume, and make a failed hard link a named failure rather than a fallback copy; staging refuses any reparse point under the release and requires `LinkType=HardLink`.

Clearing the cache does not delete the release's bytes, and hard links save build disk, not archive size; a rebuild briefly holds the new vendor tree beside the old.
