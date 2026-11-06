# Local voice work lives in a git-ignored folder, never in .work or the bundle

Voice-building work (source chapters, in-progress pools, export files) lives in `/local-voices/` at the repo root, git-ignored, so the check lane's clear step (which wipes `.work/scratch` plus `.work/portable`) never touches it. The portable assembly still ships an empty data dir and is never taught to copy it; a local install opts in by setting an absolute `data_root` at that folder. Machines share voices through voice export files, not through the bundle.

## Considered Options

- Copy the store into portable `data/` at assembly: rejected, it breaks the empty-data invariant, the staged-versus-release verify, and ships personal runs in every zip.
