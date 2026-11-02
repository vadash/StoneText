# CUDA is the only GPU backend, and Vulkan is not planned

Phonon can be built for `--device cuda` or `--device vulkan`, and the Vulkan build is cheaper on paper: it compiles its shaders into the binary at build time, so the staged component needs no toolkit DLLs and needs only `glslc`, not `nvcc`. The decision is CUDA alone. The app already carries a device mode, a `phonon.device` value, and a runtime revision that name CUDA; a Vulkan variant would add a third device mode and a second unmeasured path to the picker, the config, and the synthesis identity before any GPU number exists on this machine.

Vulkan's gain is measured: `ptts` embeds its CUDA kernels as PTX, so one build already serves every GPU the kernels were compiled for. PTX removes the per-card binary choice, not the architecture floor, because `xn` guards bf16 kernels at build time. A Vulkan build would only remove the runtime DLL set from the release, which is disk, not speed.

Vulkan returns only if CUDA proves unshippable — the upstream feature does not build for Windows, or the staged DLLs cannot load — and then as a named, measured replacement, not a second option beside it.

The CUDA backend needs an Ampere-class card: `ptts` loads it as bf16 and `xn` compiles bf16 kernels only for compute capability 8.0, so a Turing card fails at the first bf16 op with `CUDA_ERROR_NOT_FOUND`. The pinned component is built for compute capability 8.0 and runs on 8.0 and newer through forward-compatible PTX; a pre-Ampere machine can still run CPU mode.
