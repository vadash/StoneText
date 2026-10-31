---
status: accepted
date: 2026-10-31
---

# CUDA is the only GPU backend, and Vulkan is not planned

Phonon can be built for `--device cuda` or `--device vulkan`, and `docs/spec/v3.md` calls Vulkan the cheaper alternative: it compiles its shaders into the binary at build time, so the staged component needs no toolkit DLLs, and a Vulkan build needs only `glslc`, not `nvcc`. The decision is still CUDA alone. The app already carries a device mode, a `phonon.device` value, and a runtime revision that name CUDA; a Vulkan variant would add a third device mode and a second unmeasured path to the picker, the config, and the synthesis identity before any GPU number exists on this machine.

The gain Vulkan might buy is measured, not assumed. `ptts` embeds its CUDA kernels as PTX, so one build serves every GPU the kernels were compiled for; but PTX removes the per-card binary choice, not the architecture floor, because `xn` guards bf16 kernels at build time. A Vulkan build would only remove the runtime DLL set from the release, which is disk, not speed. The benchmark ticket decides whether GPU synthesis is worth shipping at all, and it measures the CUDA path.

Vulkan is not planned. It returns only if the CUDA path proves unshippable — the upstream feature does not build for Windows, or the staged DLL set cannot be made to load — and then as a named, measured replacement rather than a second option beside it.

Consequence, measured after this decision: the CUDA backend needs an Ampere-class card. `ptts` loads it as bf16 (`synth.rs:1582`), and `xn` compiles every bf16 kernel only for `__CUDA_ARCH__ >= 800` (`fill.cu:38`, `fattn.cu`), so a Turing card fails at the first bf16 op with `CUDA_ERROR_NOT_FOUND`. The pinned component is therefore built for compute capability 8.0 and runs on 8.0 and newer through forward-compatible PTX; a pre-Ampere machine can still run the CPU device mode. The owner kept CUDA and rejected Vulkan again with this evidence in hand, accepting that the only GPU present here cannot execute it.
