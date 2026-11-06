# Assemble trusts NTFS on Windows 11 and skips filesystem checks

Superseded in part by [ADR-0060](0060-build-is-three-scripts-that-trust-the-cache.md): no cache re-verify exists, and Assemble plus Publish share a 20-minute budget instead of 120 seconds; the no-filesystem-checks assumption stands.

Assemble relinks the bundle's roughly 57k files and publishes over them, and per-file hashing plus full-tree walks cannot meet the budget. We assume NTFS on Windows 11 with admin and perform zero filesystem-type, OS, or privilege checks; the hard-link pass stays the only loud failure because a link either works or throws.

## Consequences

On a non-NTFS disk no check catches a swapped or truncated file, because none reads the bytes; the recovery is to nuke `.work` and fetch again.
