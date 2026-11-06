# A runtime component with no upstream build is built by this repository's CI and pinned by URL

Superseded in part by [ADR-0060](0060-build-is-three-scripts-that-trust-the-cache.md): the component is still built here and named by URL, but no hash or size is checked.

No upstream Phonon Windows asset is GPU-enabled, and producing one needs a Rust toolchain, `nvcc`, and the CUDA runtime libraries, none of which is present on the machine that runs the build. The component is therefore built by a `workflow_dispatch` workflow in this repository that checks out `gradium-ai/xn-ptts` at a pinned commit, builds `ptts` with the `cuda` feature, and attaches the archive to a release tag of this repository. The pin then names the asset by URL and archive root, and Fetch downloads it through the same cache as the CPU component.

The workflow lives here rather than in a fork so the recipe and the bytes it produced sit in one history: the workflow file records the upstream commit, the CUDA toolkit version, and the compute capability, and the pin records what those inputs produced. It runs only on dispatch, never on push or pull request, so it cannot become a gate or a cost centre.

Release assets are mutable, so the pin names one immutable tag: a rebuild gets a new `-rN` tag and never overwrites an earlier one, and nothing verifies the downloaded bytes afterwards. Two costs are accepted: a first build needs GitHub reachable, so an offline machine can only use a pinned component, and the artifact carries its own runtime libraries beside the executable because the tool loads them dynamically — paid once in the cache and hard-linked into the portable bundle, not copied.
