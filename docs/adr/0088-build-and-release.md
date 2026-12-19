# Build and release: three scripts that trust the cache

**Three scripts, no release gate.** `Invoke-Fetch` materializes each fetch unit once into `.work/cache` (keyed by input hash), `Invoke-Assemble` hard-links immutable cache trees into the portable bundle, and `Invoke-Publish` overlays the app. There is no general manifest or hash/size gate; Calibre's MSI is the one hash-pinned exception. A corrupt cache is answered by deleting `.work` and re-fetching.

**Hard links over copies, junctions, or symlinks.** Copies double multi-gigabyte assets, junctions hide contents from recursive copies, and symlinks require privileges and store as links. Assemble wipes the bundle (preserving `data/`) before linking from immutable or replace-whole cache trees on one NTFS volume through an in-memory C# `CreateHardLinkW` helper.

**Shared CUDA stack and WOF compaction.** Python runtimes strip build artifacts, bytecode caches, and unused package tests while keeping runtime-imported `testing` modules, and `omnivoice` and `stt` share one staged CUDA torch tree via `._pth`. Shipped trees are NTFS WOF-compacted once in cache, and download pruning deletes unshared archives without breaking Fetch skips.

**Windows PowerShell 7.4+ and dispatch-built CUDA.** Scripts require PowerShell 7.4+ on Windows (Job Objects, `robocopy /MIR`, ghost Win32 desktop) and stay flat dot-sourced parts rather than modules. Components without upstream releases (CUDA Phonon) build via GitHub Actions dispatch and pin by immutable release URL. Mechanics, pins, and `.work` ownership live in [docs/agents/build.md](../agents/build.md).
