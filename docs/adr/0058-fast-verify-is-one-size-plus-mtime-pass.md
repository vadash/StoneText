# Fast verify is one size-plus-mtime pass over the release

One `EnumerateFiles` pass collects `(relativePath, Length, LastWriteTimeUtc)` and compares against the manifest plus mtime sidecar. A full match passes with zero hashes; only new, size-changed, or mtime-changed paths are hashed. The multi-walk layout, purity, and per-section recursions are deleted.
