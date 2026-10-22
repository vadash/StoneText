# Windows runtime — primary-source facts for the accepted stack (research)

Supports issue #11, ["Choose the Windows application stack and source/data folder layout"](https://github.com/vadash/StoneText/issues/11) — the decision and its product detail live there. This file records durable, cited facts and the evidence limits behind them. Accepted stack: C# WPF on .NET 10 LTS, with isolated CPython embeddable BookNLP/Edge worker processes. Record date: 2026-10-21. Distilled from the wayfinder evidence files (`.work/wayfinder/desktop-packaging-evidence.md`, `big-model-evidence.md`, `portable-runtime-evidence.md`), which are disposable — this file is self-contained.

## 1. Verification limits (documentation-only)

- **Nothing was built, installed, executed, or downloaded** (documentation/metadata fetches only). No portable bundle was assembled or probed; the portable smoke proof in issue #13's requirements remains future work. Superseded for the analysis slice by issue #17 (2026-10-22): the bundled worker and the desktop smoke scenarios ran live against the published bundle; measured values and remaining evidence limits are in §5.
- **No clean-Windows playback proof exists.** WPF `MediaPlayer` codec coverage (MP3/WAV) on a stock Windows 11 machine is not stated in the API documentation and was not tested. Documented API support is the only claim made here.
- **No RAM figure exists in first-party BookNLP source** — not in this file's sources, not in any BookNLP code. A measured peak for the shipped bundle now exists in §5 (Alice tome, 2026-10-22); it is tome-scale, not a whole-book envelope.
- Unverified (**U**) items are labeled; design-level statements are labeled **[INFERENCE]**.
- Licensing/redistribution review is out of scope (personal-use decision).

## 2. GUI runtime: .NET 10 LTS + WPF, self-contained folder publish

- .NET 10 is an active LTS release; the 10.0.13 runtime patch was current as of 2026-10-21, supported until 2028-11-14 ([.NET support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)).
- `dotnet publish -r win-x64 --self-contained true` produces "a publishing folder that includes a platform-specific executable …, app dependencies, and the .NET runtime required to run the app"; "The environment that runs the app doesn't need to have the .NET runtime preinstalled". Self-contained apps "don't roll forward" to newer runtime patches and are larger ([application publishing](https://learn.microsoft.com/en-us/dotnet/core/deploying/)).
- **Folder publish, not single-file**: single-file self-contained apps extract to disk before start when native binaries are embedded — on Windows "to a directory under `%TEMP%/.net`" ([single-file overview](https://learn.microsoft.com/en-us/dotnet/core/deploying/single-file/overview/)). A folder publish runs in place from its publishing folder with no extraction step, which is the system-temp-free shape.
- WPF is "a Windows-only user interface (UI) framework" ([WPF overview](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/overview/)); the project uses `Microsoft.NET.Sdk.Desktop`, a Windows TFM (e.g. `net10.0-windows`), and `UseWPF=true` ([desktop SDK MSBuild properties](https://learn.microsoft.com/en-us/dotnet/core/project-sdk/msbuild-props-desktop)).
- No trimming size mitigation: "almost no WPF apps are runnable after trimming, so trimming support for WPF is currently disabled in the .NET SDK"; ReadyToRun remains available for startup time ([trimming incompatibilities](https://learn.microsoft.com/en-us/dotnet/core/deploying/trimming/incompatibilities)).
- Native DLL completeness: the .NET Windows prerequisites page lists the Visual C++ Redistributable only for Windows 7 SP1/8.1/Server 2012 (and as remediation for specific DLL errors) — no entry for Windows 10/11 ([.NET on Windows prerequisites](https://learn.microsoft.com/en-us/dotnet/core/install/windows)). The self-contained folder ships the runtime's native binaries alongside the app.

## 3. Workers: CPython embeddable, vendored dependencies

- The embeddable package is CPython's one artifact "for application-local distributions", "intended for acting as part of another application", and "(almost) fully isolated from the user's system, including environment variables, system registry settings, and installed packages". The standard library ships as pre-compiled `.pyc` in a ZIP; **pip and the documentation are not included**: "Using pip to manage dependencies as for a regular Python installation is not supported with this distribution"; "third-party packages should be treated as part of the application ('vendoring')" ([Using Python on Windows §4.4](https://docs.python.org/3.12/using/windows.html#the-embeddable-package)).
- It does **not** include the Microsoft C Runtime — "the responsibility of the application installer to provide this"; the docs' detection rule is finding `ucrtbase.dll` in the system directory (same section).
- Isolation mechanism: when a `._pth` file exists, "all registry and environment variables are ignored, isolated mode is enabled, and `site` is not imported unless one line in the file specifies `import site`"; each path line "may be absolute or relative to the location of the file" ([sys.path initialization](https://docs.python.org/3/library/sys_path_init.html)) — the documented mechanism that lets a moved tree self-locate with no machine state.
- **A copied dev venv is not a shippable runtime**: a venv is "Not considered as movable or copyable – you just recreate the same environment in the target location"; its scripts and `pyvenv.cfg` bind to absolute paths on the creating machine ([venv](https://docs.python.org/3/library/venv.html)). Dependencies are vendored into the shipped tree at build time; **pip is never invoked at runtime** (unsupported on the embeddable; unnecessary on a pre-built tree).
- Worker-side native DLLs: torch documents the Windows failure mode `ImportError: DLL load failed: The specified module could not be found` and instructs manually installing the VC++ redistributable ("since we didn't pack some libraries and VS2017 redistributable files in") ([PyTorch Windows FAQ](https://docs.pytorch.org/docs/2.14/notes/windows.html)); the embeddable adds the UCRT responsibility above. Both are declared prerequisites of the bundle, not machine assumptions.
- The Edge worker is an online API client with no local model assets; bundling does not make Edge synthesis offline (issue #11 requirement).
- **Implementation (issue #17, 2026-10-22):** `build/Invoke-WorkerBundle.ps1` builds the bundle at `.work/worker-bundle` (runtime/booknlp embeddable 3.12.10 + vendored packages, workers/booknlp, models) and writes `build/worker-manifest.json` — every download hash-checked against pinned SHA-256s, 63 pinned packages (torch 2.14.1 CPU), 9 model hashes, spaCy en_core_web_sm-3.8.0 loaded from the explicit `models/spacy` location. The shipped runtime `._pth` is `python312.zip`/`.`/`packages`/`../../workers/booknlp`/`import site`: fully path-relative, isolated mode, no ambient machine state.

## 4. BookNLP big model (English) — exact asset inventory

Source: BookNLP at pinned commit `3d900fc2224e55960c3363826ae28539b77b4204` (2024-07-12, latest `main`). Sizes verified 2026-10-21 by HTTP HEAD `Content-Length` (no bodies downloaded) and HF/PyPI API metadata.

**Checkpoints** — three first-run downloads into `model_path` (`english_booknlp.py:55-73`, from `people.ischool.berkeley.edu/~dbamman/booknlp_models/`):

| Component | File | Bytes | Base BERT |
|---|---|---:|---|
| entity tagger | `entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model` | 311,346,637 | `L-6_H-768_A-12` |
| coref | `coref_google_bert_uncased_L-12_H-768_A-12-v1.0.model` | 446,250,373 | `L-12_H-768_A-12` |
| speaker attribution | `speaker_google_bert_uncased_L-12_H-768_A-12-v1.0.1.model` | 438,641,129 | `L-12_H-768_A-12` |
| **Total** | | **1,196,238,139 B = 1.114 GiB** | |

**Hugging Face assets** pulled at first component init — each component does `BertTokenizer.from_pretrained` (slow tokenizer: `vocab.txt` only) and `BertModel.from_pretrained` (`config.json` + `pytorch_model.bin`), then overwrites the BERT weights from the checkpoint via `load_state_dict` (torch path only; the repos' TF/Flax artifacts are never pulled). Both repos lastModified 2021-05-19, license tag `apache-2.0` (HF API):

| HF repo | Files pulled | Bytes |
|---|---|---:|
| `google/bert_uncased_L-6_H-768_A-12` | `pytorch_model.bin` | 270,341,459 |
| | `config.json` | 384 |
| | `vocab.txt` | 231,508 |
| `google/bert_uncased_L-12_H-768_A-12` | `pytorch_model.bin` | 440,472,395 |
| | `config.json` | 385 |
| | `vocab.txt` | 231,508 |

Coref and speaker derive the same L-12 repo id (source-verified strip rules in `tagger.py`, `speaker_attribution.py`, `litbank_coref.py`, `bert_coref_quote_pronouns.py` @ `3d900fc`) — fetched once into the HF cache. Torch-path HF cache total ≈ **711 MB**.

**Everything else:**

- spaCy `en_core_web_sm` is **not on PyPI**; installed from the `explosion/spacy-models` release wheel `en_core_web_sm-3.8.0-py3-none-any.whl` = **12,806,118 B** ([release 3.8.0](https://github.com/explosion/spacy-models/releases/tag/en_core_web_sm-3.8.0)).
- `booknlp` 1.0.8 wheel = 2,421,582 B (PyPI). Its declared `requires_dist` includes `tensorflow>=1.15`, which the package never imports — the shipped dependency set must be owned explicitly, not taken from `install_requires` as-is.
- Computed asset total ≈ **1.9 GB** (1.114 GiB checkpoints + ≈711 MB HF cache + ≈13 MB spaCy), a one-time cache shared by all books. This is download-size arithmetic — on-disk/bundle size is **U** (not measured).
- Single-host supply risk: all 1.196 GB of checkpoints come from one Berkeley host (the repo's latest commit is a fix to that URL) — shipping the assets in the bundle is an availability requirement, not only an offline one.

## 5. Big model on CPU — documented behavior only

- **CPU is the default path.** Each NN component auto-selects `torch.device("cuda" if torch.cuda.is_available() else "cpu")` (`entity_tagger.py:11`, `bert_qa.py:14`, `bert_coref_quote_pronouns.py:28` @ `3d900fc`); `requires_dist` has no CUDA constraint. PyPI's torch win_amd64 wheels are the CPU builds; CUDA wheels exist only on `download.pytorch.org` indexes ([PyTorch Windows FAQ](https://docs.pytorch.org/docs/2.14/notes/windows.html), [transformers installation](https://huggingface.co/docs/transformers/en/installation)).
- README timings for *The Secret Garden* (99K tokens), big model ([README.md:14-28](https://github.com/booknlp/booknlp/blob/main/README.md)): CPU 2019 MacBook Pro **15.4 min**; CPU 10-core server **5.2 min**; GPU Titan RTX **2.2 min**. The README calls big "fit for GPUs and multi-core computers" — positioning, not a hardware minimum. The 10-core datapoint is the strongest CPU scaling signal (≈3× the laptop); the core-count/time curve is undocumented. Token-length scaling is undocumented (no formula, no max book size, no OOM guidance).
- **Documented memory limits: none.** No RAM figure, minimum spec, memory knob, or max-document guidance exists in the README or anywhere in the repository tree at the pinned commit. Any "minimum spec" is the project's own budget and requires measurement before shipping.
- **No internal parallelism**: no `multiprocessing`/`threading`/pool anywhere in the pipeline sources at the pinned commit; one process processes one book sequentially. The only intra-process parallelism is torch's own CPU intra-op pool (default: all physical cores; BookNLP never sets `torch.set_num_threads`/`OMP_NUM_THREADS`).
- Internal batching is hard-coded and not configurable: entity 32 sentences/batch (`entity_tagger.py:92`), speaker 32 quotes/batch (`speaker_attribution.py:74`), coref 128 sentences/batch with `MAX_PREVIOUS_MENTIONS = 20` (`bert_coref_quote_pronouns.py:657,371`).
- Big's accuracy gains are README-reported, never re-measured locally (B³ 89.9 vs 86.4; coref 79.0 vs 76.4; entity 90.0 vs 88.2).
- **Strict dependency ownership, no blanket non-strict shim**: issue #13's resolution — "Do not … use blanket non-strict checkpoint loading that could hide model mismatches." The shipped dependency set must load big's three checkpoints with strict `load_state_dict`. The pinned set is verified on the small model's checkpoints only; big under the pinned set is an explicit open verification item. The pinned set must also replace the declared deps (dropping never-imported `tensorflow`), which requires a resolution run to settle.
- **Implementation (issue #17, 2026-10-22):** the pinned set was resolved (`build/worker-manifest.json`: torch 2.14.1 CPU, transformers/tokenizers/spacy 3.8.x, no tensorflow). The one owned narrow compatibility patch `build/patches/booknlp/strict_load_position_ids.py` (applied to the vendored copy by `build/Invoke-WorkerBundle.ps1`, exact-snippet verified, compiles) drops only the obsolete non-persistent `bert.embeddings.position_ids` buffer the checkpoints carry — all real weights still load strict; it does not widen `strict=False`. Big-model checkpoints are pinned by SHA-256 in the same manifest and shipped in the bundle (no runtime download).
- Windows launcher fact (source-verified): `model_file.split("/")[-1]` on a backslashed `model_path` returns the whole path → `HFValidationError`; pass `model_path` with trailing forward slashes (three components do this split independently, `english_booknlp.py` @ `3d900fc`).

### 5.1 Measured on the shipped bundle (issue #17 smoke, 2026-10-22)

Live run of the published app, relocated to a path with spaces and non-ASCII characters (`St one Tëxt Böök Äpp`) and started from a different working directory. Input: Alice's Adventures in Wonderland tome 1 — Project Gutenberg #11 `pg11.txt` validated whole (SHA-256 `01b38ea4c710a84bc18d0bd41271a5a1a92b94e97b2812f4dece97d4a694725e`, 174,311 bytes, 12 chapter headers), payload chapters 1–2 (4,274 words; chapter 2 excluded, so 2,182 words reached the model input; the excluded chapter's probe sentence is absent from analysis input, source spans, and model input). The tome is rebuilt per run; that run's EPUB SHA-256 `41bdfbbc39183381edbcbb79921e24b813141f1305473eb0481096a6e5d3137b` is in the smoke evidence. This input size proves mechanics only — per the user amendment of 2026-10-22 it makes **no** whole-book resource or arbitrary-size support claim.

- **Measurements:** peak working set 2,026,082,304 bytes (≈2.0 GB), elapsed 41.08 s, peak per-conversion analysis work-disk 261,228 bytes (≈0.25 MB).
- **Versions:** python 3.12.10, torch 2.14.1+cpu, transformers 5.20.2, tokenizers 0.23.3, spacy 3.8.16, thinc 8.3.13, booknlp 1.0.8 (pins + hashes in `build/worker-manifest.json`).
- **4/1 CPU policy before model work:** `OMP_NUM_THREADS`/`MKL_NUM_THREADS`/`OPENBLAS_NUM_THREADS`=4; runtime-reported `at::get_num_threads() = 4`, inter-op 1, MKL 4. One worker process; the interpreter default of 6 threads was overridden.
- **Result quality:** 4 review rows ranked by dialogue-passage count (Alice — 36 passages, alias "poor Alice", sample quotation; mention-only clusters at 1 passage below her); worker exited before review; no orphan workers.
- **Network honesty:** `network.exercised = false`. The run used the production offline path — `HF_HUB_OFFLINE=1`, `TRANSFORMERS_OFFLINE=1`, `HF_DATASETS_OFFLINE=1` set before any transformers import — which is env-only, **not** kernel enforcement, and nothing downloaded. The no-capability AppContainer block (ContainerProbe) is opt-in and was not exercised.
- **Still unexercised:** kernel-enforced network denial; full-book-scale RAM/time/disk envelopes; clean-Windows release probe and expanded full-bundle size (final workflow ticket).
- **Failure paths proven live:** missing bundle assets → visible named failure "Missing worker bundle assets … Missing: …entities….model"; corrupt checkpoint → "could not load the BookNLP checkpoints"; both dialogs surfaced by name, nothing downloaded, Analyze re-enabled afterwards.
- **Interruption proven live (same smoke):** cancel mid-run → dialog "Analysis was cancelled; no result was committed", zero review rows, Analyze re-enabled, worker gone, app exit 0, no committed result; hard termination of the live app mid-run (worker liveness proven first) → the kill-on-close job reaped the worker and no result was ever committed; window close during analysis → app drained and exited 0 with the worker gone and no committed result. Analysis has no persisted progress: restart begins at import with a fresh conversion identity.

## 6. Direct preview playback (WPF)

- WPF ships `System.Windows.Media.MediaPlayer` ("Provides media playback"). In independent mode the app controls playback via `Open`/`Play`/`Pause`/`Stop` with `Position`/`Volume`; audio-only use is supported — video output is optional ([MediaPlayer API](https://learn.microsoft.com/en-us/dotnet/api/system.windows.media.mediaplayer)). Primary overview: [Multimedia overview](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/graphics-multimedia/multimedia-overview) (WPF multimedia: `MediaPlayer`/`MediaElement` for audio and video playback).
- **U — no clean-Windows playback proof.** The API docs do not enumerate MP3/WAV codec coverage for a stock machine, and no playback probe was run. Direct preview playback is documented-API-supported; actual codec behavior on a clean Windows 11 target must be proven by the later smoke check before any support claim.

## 7. Process containment primitives

**Named mutex (single instance):**

- Kernel named objects have one namespace per session plus a `Global\` namespace. "The more common case of running the application once per session is supported by default because the named object is created in a per session namespace"; `Global\` reaches all sessions ([Kernel object namespaces](https://learn.microsoft.com/en-us/windows/win32/termserv/kernel-object-namespaces)).
- Detection is `CreateMutex` + `GetLastError() == ERROR_ALREADY_EXISTS`. A name matching an existing event/semaphore/waitable timer/job/file-mapping fails with `ERROR_INVALID_HANDLE` (shared namespace) — use a distinctive name ([CreateMutexW](https://learn.microsoft.com/en-us/windows/win32/api/synchapi/nf-synchapi-createmutexw)). `SeCreateGlobalPrivilege` applies only to file-mapping/symlink objects, not mutexes ([Kernel object namespaces](https://learn.microsoft.com/en-us/windows/win32/termserv/kernel-object-namespaces)).
- .NET wrapper: `System.Threading.Mutex` — "Named system mutexes are visible throughout the operating system", with `Global\`/`Local\` prefixes; by default the mutex is not restricted to the creating user ([Mutex API](https://learn.microsoft.com/en-us/dotnet/api/system.threading.mutex)).
- Scope choice (per-session vs machine-wide) and the accompanying data-folder lock are issue #11 decisions; this file records only the mechanism facts.

**Job object (worker kill-on-close):**

- "After a process is associated with a job, by default any child processes it creates using `CreateProcess` are also associated with the job" (breakaway flags can change this) ([Job Objects](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects)).
- Kill-on-close: with `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`, "closing the last job object handle terminates all associated processes and then destroys the job object itself"; `TerminateJobObject` is the explicit bulk terminate (same page).
- "After a process is associated with a job, the association cannot be broken" (absent breakaway limits); nested jobs are supported since Windows 8 / Server 2012 — the Windows 11 target qualifies (same page).
- **[INFERENCE — design]**: the GUI creates a kill-on-close job, holds the handle for its lifetime, and spawns all workers into it; GUI death by any means closes the handle and the OS kills the workers. Pitfall: workers must not inherit duplicate job handles, or a survivor keeps the job alive.
- **Proven live (issue #17 smoke, 2026-10-22):** hard-terminating the app mid-analysis left no orphan python process and no late committed result; graceful cancel and window-close paths were proven in the same run (§5.1).

## 8. Rejected alternatives (context only)

A Python/PySide6 GUI and a Tkinter GUI were researched and rejected for v1 (second GUI-grade runtime and/or no built-in MP3 playback in the stdlib; the frozen-interpreter limitations are moot with the accepted .NET GUI). The comparison evidence lives in the wayfinder research, not reproduced here.

## Sources

- .NET: [support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core), [application publishing](https://learn.microsoft.com/en-us/dotnet/core/deploying/), [single-file overview](https://learn.microsoft.com/en-us/dotnet/core/deploying/single-file/overview/), [WPF overview](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/overview/), [desktop SDK MSBuild properties](https://learn.microsoft.com/en-us/dotnet/core/project-sdk/msbuild-props-desktop), [trimming incompatibilities](https://learn.microsoft.com/en-us/dotnet/core/deploying/trimming/incompatibilities), [.NET on Windows prerequisites](https://learn.microsoft.com/en-us/dotnet/core/install/windows).
- WPF media: [Multimedia overview](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/graphics-multimedia/multimedia-overview) (primary), [MediaPlayer API](https://learn.microsoft.com/en-us/dotnet/api/system.windows.media.mediaplayer).
- CPython: [Using Python on Windows 3.12](https://docs.python.org/3.12/using/windows.html) (§4.4 embeddable), [sys.path initialization](https://docs.python.org/3/library/sys_path_init.html), [venv](https://docs.python.org/3/library/venv.html).
- BookNLP: pinned source `3d900fc2224e55960c3363826ae28539b77b4204` (`english_booknlp.py:55-73`, `entity_tagger.py:11,92`, `bert_qa.py:14`, `speaker_attribution.py:74`, `litbank_coref.py:15-16`, `bert_coref_quote_pronouns.py:28,371,657`), [README.md:14-28](https://github.com/booknlp/booknlp/blob/main/README.md).
- Live metadata 2026-10-21: HTTP HEAD on the three Berkeley checkpoint URLs; HF API `google/bert_uncased_L-6_H-768_A-12` and `google/bert_uncased_L-12_H-768_A-12` (`?blobs=true`); PyPI `booknlp/json`; [explosion/spacy-models release 3.8.0](https://github.com/explosion/spacy-models/releases/tag/en_core_web_sm-3.8.0).
- PyTorch: [Windows FAQ (2.14)](https://docs.pytorch.org/docs/2.14/notes/windows.html). Hugging Face: [transformers installation](https://huggingface.co/docs/transformers/en/installation).
- Windows API: [Kernel object namespaces](https://learn.microsoft.com/en-us/windows/win32/termserv/kernel-object-namespaces), [CreateMutexW](https://learn.microsoft.com/en-us/windows/win32/api/synchapi/nf-synchapi-createmutexw), [Job Objects](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects).
- Decisions referenced (detail lives there, not here): issue #11 ["Choose the Windows application stack and source/data folder layout"](https://github.com/vadash/StoneText/issues/11), issue #13 (dependency/distribution requirements).
