# Publish fast path assumes NTFS on Windows 11 with admin and skips filesystem checks

A no-change re-publish must finish within 120 seconds over a 2.7M-entry `.work` tree, which per-file SHA-256 plus eight full-tree walks cannot meet. We assume NTFS on Windows 11 with admin and perform zero filesystem-type, OS, or privilege checks; the existing hard-link staging stays the only loud failure because a link either works or throws.

## Consequences

On a non-NTFS disk the size-plus-mtime check can pass a swapped or truncated file silently; the recovery is to nuke `.work` and redownload.
