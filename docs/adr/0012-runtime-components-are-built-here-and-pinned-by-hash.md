---
status: accepted
date: 2026-10-31
---

# A runtime component with no upstream build is built by this repository's CI and pinned by hash

No upstream Phonon Windows asset is GPU-enabled, and producing one needs a Rust toolchain, `nvcc`, and the CUDA runtime libraries; none of that is present on the machine that runs the build. The component is therefore built by a `workflow_dispatch` workflow in this repository, which checks out `gradium-ai/xn-ptts` at a pinned commit, builds `ptts` with the `cuda` feature, and attaches the archive to a release tag of this repository. The pin then names the asset by URL, size, and sha256 like every other asset, and Build downloads it through the same cache and the same verifier as the CPU component.

The workflow lives here rather than in a fork of the upstream repository, so the recipe and the bytes it produced sit in one history: the workflow file records the upstream commit, the CUDA toolkit version, and the compute capability, and the pin records what those inputs produced. It runs only on dispatch, never on push or pull request, so it cannot become a gate or a cost centre.

Release assets are mutable, so the hash is what freezes the bytes: a rebuild gets a new `-rN` tag and never overwrites an earlier one. Two costs are accepted. A first build needs GitHub reachable, so a machine that is offline cannot produce a new component — it can only use a pinned one. And the artifact carries its own runtime libraries beside the executable, because the tool loads them dynamically; that size is paid once in the cache and hard-linked into the release, not copied.
