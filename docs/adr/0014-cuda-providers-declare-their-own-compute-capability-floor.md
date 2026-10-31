---
status: accepted
date: 2026-11-01
---

# A CUDA provider declares its own compute capability floor

A CUDA provider declares its own compute capability floor, or declares none. The floor is a property of that provider's runtime, not a system-wide CUDA policy: two providers that both need a CUDA device can cover different architectures, and availability reports each one on its own terms. `PhononRuntimeVariant.MinimumCudaComputeCapability` declares 8.0 for the Phonon CUDA variant, because its pinned prebuilt component's bf16 kernels exist only from that architecture ([ADR-0011](0011-cuda-is-the-only-gpu-backend.md)). `PhononProvider.CapabilityUnavailable` enforces the declared floor against the probe's answer and names the floor and the value found whenever the card falls short.

The OmniVoice provider declares no floor, and its class comment records why: its staged torch runtime selects kernels for the card it finds at load time, so any card the probe can name has kernels that runtime can execute. Its unavailability path therefore reports only the absence of a usable CUDA device or an unreadable answer, never a version comparison.

One uniform floor for every CUDA provider was rejected. It would refuse cards that a provider's own runtime supports, turning a limitation of one pinned component into a rule over providers that do not share it. Availability still asks the one bounded `nvidia-smi` question, and each provider interprets that answer by its own declaration.

Consequence: a pre-Ampere card can run a CUDA provider whose runtime supports it and be refused one whose pinned kernels do not, and each provider's unavailability names its own floor. This record claims no observation on a particular card; the measured record lands in `docs/spec/evidence.md`.
