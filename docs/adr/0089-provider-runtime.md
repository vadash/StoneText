# Provider runtime: pinned children, declared formats, CUDA-only GPU

Every TTS and FFmpeg child starts suspended with below-normal CPU priority and very-low IO priority, both set and read back before resume; BookNLP keeps normal priority. A disagreeing read-back terminates the suspended child, and background-mode shortcuts are avoided because they fail on suspended children. Core-pinned children leave core zero free for the UI.

**Providers declare their own native format.** Snapshot, work-tree extension, measurer, and recovery read the provider's declaration so no per-container constant can drift. Measurement is strict — wrong rates, trailing bytes, or a bitrate on PCM are rejections, never coercions. The chunk limit is the narrowest participating provider's; OmniVoice declares a shorter limit below its internal re-chunk threshold so StoneText keeps seam control.

**CUDA is the only GPU backend.** Vulkan is not planned: `ptts` embeds PTX so one CUDA build serves every supported card. Phonon's CUDA runtime declares an Ampere floor for its bf16 kernels while providers without that constraint declare none; older GPUs fall back to CPU mode or other providers.

**Worker boundaries stay isolated.** Phonon runs one pinned `ptts` child per chunk (no server/stdin mode; startup is small vs chunk wall time). Protocol and model quirks stay inside each worker so vendored wheels stay unpatched: Edge owns script-subtag normalization and MP3 frame integrity; OmniVoice owns clone-prompt caching, active-speech `ref_rms` leveling, soft peak scaling, and per-conversion designed-voice anchors under `anchors/` so speaker identity survives restarts and worker pools.
